using CommunityToolkit.Mvvm.Messaging;
using Paway.Helper;
using Paway.Model;
using Paway.WPF;
using System.Windows;
using System.Windows.Controls;

using FaceRec.Core;

namespace FaceRec.Win
{
    public class MainWindowModel : ViewModelBasePlus
    {
        private Frame frame;
        private Page facePage;
        private Page galleryPage;

        private string _title;
        public string Title
        {
            get { return _title; }
            set { _title = value; OnPropertyChanged(); }
        }

        private int _selectedIndex;
        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                _selectedIndex = value; OnPropertyChanged();
                switch (value)
                {
                    case 0:
                        this.Title = "人脸注册与识别（InsightFace 1:N）";
                        if (facePage == null) facePage = ViewModelLocator.GetViewInstance<FacePage>();
                        frame.Content = facePage;
                        break;
                    case 1:
                        this.Title = "底库管理（1:N 特征库）";
                        if (galleryPage == null) galleryPage = ViewModelLocator.GetViewInstance<GalleryPage>();
                        frame.Content = galleryPage;
                        break;
                }
            }
        }

        public MainWindowModel()
        {
            WeakReferenceMessenger.Default.Register<StatuMessage>(this, (obj, msg) =>
            {
                this.BeginInvoke(() =>
                {
                    switch (msg.Level)
                    {
                        case LevelType.Warn:
                            if (msg.IHit) PMethod.Hit(msg.Ower ?? PConfig.Window, msg.Msg, ColorType.Warn);
                            break;
                        case LevelType.Error:
                            if (msg.IHit) PMethod.Hit(msg.Ower ?? PConfig.Window, msg.Msg, ColorType.Error);
                            break;
                        default:
                            if (msg.IHit) PMethod.Hit(msg.Ower ?? PConfig.Window, msg.Msg);
                            break;
                    }
                });
            });
            WeakReferenceMessenger.Default.Register<MainLoadMessage>(this, (obj, msg) =>
            {
                if (msg.Obj is Frame frame)
                {
                    this.frame = frame;
                    SelectedIndex = 0;
                }
            });
        }
    }
}
