using FaceRec.Core;
using Paway.WPF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FaceRec.Server
{
    /// <summary>
    /// 服务端后台「底库管理」窗口：查看注册人员（缩略图 / 类型 / 编号 / 样脸数 / 时间 / 来源）、
    /// 按姓名搜索、按类型筛选、删除选中、清空底库、刷新。数据与 HTTP 接口共用同一个 FaceApiService 底库（持锁读写）。
    /// </summary>
    public partial class GalleryWindow : WindowEXT
    {
        /// <summary>列表项：缩略图在首次被界面取用时才读文件（配合虚拟化，万人列表不卡）</summary>
        public sealed class GalleryItem
        {
            public GalleryPerson Person { get; set; }
            public string ThumbPath { get; set; }
            private ImageSource thumb;
            private bool loaded;

            public ImageSource Thumb
            {
                get
                {
                    if (!loaded)
                    {
                        loaded = true;
                        thumb = LoadThumb(ThumbPath);
                    }
                    return thumb;
                }
            }
            public string TypeText => string.IsNullOrWhiteSpace(Person.Type) ? "未分类" : Person.Type;
            public string Title => string.IsNullOrEmpty(Person.Type)
                ? $"{Person.Name}（编号 {Person.Id}）"
                : $"[{Person.Type}] {Person.Name}（编号 {Person.Id}）";
            public string Detail => $"类型 {TypeText} · 样脸 {Person.SampleCount} 条 · 注册 {Person.CreatedLocal:yyyy-MM-dd HH:mm} · 来源 {(string.IsNullOrWhiteSpace(Person.Source) ? "-" : Person.Source)}";

            private static ImageSource LoadThumb(string path)
            {
                try
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                    var bytes = File.ReadAllBytes(path);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 96;
                    bmp.StreamSource = new MemoryStream(bytes);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
                catch { return null; }
            }
        }

        private readonly FaceApiService svc;
        private string nameFilter = "";
        private string typeFilter = "";
        private int selectedPersonId = -1;
        private bool suppressTypeFilter;
        private bool subscribed;

        public GalleryWindow(FaceApiService service)
        {
            svc = service ?? throw new ArgumentNullException(nameof(service));
            InitializeComponent();
            Loaded += (s, e) =>
            {
                if (!subscribed)
                {
                    svc.GalleryChanged += OnServiceGalleryChanged;
                    subscribed = true;
                }
                RefreshList();
            };
            Closed += (s, e) =>
            {
                if (subscribed)
                {
                    try { svc.GalleryChanged -= OnServiceGalleryChanged; } catch { }
                    subscribed = false;
                }
            };
        }

        private void OnServiceGalleryChanged()
        {
            if (!subscribed || Dispatcher == null || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsLoaded) RefreshList();
            }));
        }

        private void RefreshList()
        {
            List<GalleryPerson> people;
            try
            {
                people = svc.SnapshotPeople();
            }
            catch (Exception ex)
            {
                tbSummary.Text = "底库读取失败：" + ex.Message;
                tbFolder.Text = "";
                lbPeople.ItemsSource = null;
                return;
            }

            // 类型筛选下拉：全部类型 + 底库中实际存在的类型
            var types = people
                .Select(p => string.IsNullOrWhiteSpace(p.Type) ? "未分类" : p.Type)
                .Distinct()
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (typeFilter.Length > 0 && !types.Contains(typeFilter)) typeFilter = "";
            suppressTypeFilter = true;
            try
            {
                cbTypeFilter.Items.Clear();
                cbTypeFilter.Items.Add("全部类型");
                foreach (var t in types) cbTypeFilter.Items.Add(t);
                cbTypeFilter.SelectedIndex = typeFilter.Length == 0 ? 0 : types.IndexOf(typeFilter) + 1;
            }
            finally { suppressTypeFilter = false; }

            var list = new List<GalleryItem>(people.Count);
            string kw = (nameFilter ?? "").Trim();
            foreach (var p in people)
            {
                if (typeFilter.Length > 0)
                {
                    string pt = string.IsNullOrWhiteSpace(p.Type) ? "未分类" : p.Type;
                    if (!string.Equals(pt, typeFilter, StringComparison.OrdinalIgnoreCase)) continue;
                }
                if (kw.Length > 0 && (string.IsNullOrEmpty(p.Name) || p.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                list.Add(new GalleryItem { Person = p, ThumbPath = SafeThumbPath(p) });
            }
            lbPeople.ItemsSource = list;
            if (selectedPersonId >= 0)
            {
                var hit = list.FirstOrDefault(c => c.Person.Id == selectedPersonId);
                if (hit != null) lbPeople.SelectedItem = hit;
            }

            int totalEmb = people.Sum(p => p.SampleCount);
            long size = 0;
            try
            {
                var fi = new FileInfo(Path.Combine(svc.GalleryFolder, "gallery.bin"));
                if (fi.Exists) size = fi.Length;
            }
            catch { }
            string summary = $"底库：{people.Count} 人 / {totalEmb} 条特征 · 特征文件 {size / 1048576.0:F2} MB";
            if (typeFilter.Length > 0 && kw.Length > 0)
                summary += $" · 筛选 [{typeFilter}] + 搜索「{kw}」{list.Count} 人";
            else if (typeFilter.Length > 0) summary += $" · 筛选 [{typeFilter}] {list.Count} 人";
            else if (kw.Length > 0) summary += $" · 搜索「{kw}」{list.Count} 人";
            tbSummary.Text = summary;
            tbFolder.Text = "目录：" + svc.GalleryFolder;

            if (people.Count > 0)
            {
                var parts = types.Select(t => $"{t} {people.Count(p => (string.IsNullOrWhiteSpace(p.Type) ? "未分类" : p.Type) == t)} 人");
                tbHint.Text = "共 " + people.Count + " 人（" + string.Join(" / ", parts) + "）；当前显示 " + list.Count + " 人。服务运行中，Web / 小程序新注册的人员会自动刷新到列表。";
            }
            else
            {
                tbHint.Text = "底库为空。可通过 Web 页面、微信小程序接口或 FaceRec.Win 注册人脸。";
            }
        }

        private string SafeThumbPath(GalleryPerson p)
        {
            try { return svc.GetThumbPath(p); }
            catch { return null; }
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            if (tbSearch == null) return;
            nameFilter = tbSearch.Text ?? "";
            RefreshList();
        }

        private void OnTypeFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressTypeFilter || cbTypeFilter == null) return;
            int idx = cbTypeFilter.SelectedIndex;
            typeFilter = idx <= 0 ? "" : (cbTypeFilter.Items[idx] as string ?? "");
            RefreshList();
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            selectedPersonId = (lbPeople.SelectedItem as GalleryItem)?.Person.Id ?? -1;
        }

        private void ToRefresh(object sender, RoutedEventArgs e)
        {
            RefreshList();
            PMethod.Hit(this, $"已刷新：{svc.PersonCountNow} 人 / {svc.EmbeddingCountNow} 条特征");
        }

        private void ToRemoveSelected(object sender, RoutedEventArgs e)
        {
            var item = lbPeople.SelectedItem as GalleryItem;
            if (item == null)
            {
                PMethod.Hit(this, "请先在列表里选中要删除的人员", ColorType.Warn);
                return;
            }
            var answer = MessageBox.Show(this,
                $"确定从底库删除【{item.Person.Name}】（编号 {item.Person.Id}，样脸 {item.Person.SampleCount} 条）？\n删除后其缩略图与特征一起移除，不可恢复；Web / 小程序端也会同步生效。",
                "删除人员", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            try
            {
                selectedPersonId = -1;
                if (svc.RemovePersonForAdmin(item.Person.Id))
                {
                    PMethod.Hit(this, $"已删除【{item.Person.Name}】（剩余 {svc.PersonCountNow} 人）");
                    RefreshList();
                }
                else
                {
                    PMethod.Hit(this, "该人员已不存在（可能已被其他端删除）", ColorType.Warn);
                    RefreshList();
                }
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, "删除失败：" + ex.Message, ColorType.Error);
            }
        }

        private void ToClearAll(object sender, RoutedEventArgs e)
        {
            int n = svc.PersonCountNow;
            if (n == 0)
            {
                PMethod.Hit(this, "底库已经是空的", ColorType.Warn);
                return;
            }
            var answer = MessageBox.Show(this,
                $"确定清空底库全部 {n} 人 / {svc.EmbeddingCountNow} 条特征？\n此操作不可恢复；Web / 小程序端也会同步生效。",
                "清空底库", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            try
            {
                selectedPersonId = -1;
                int cleared = svc.ClearGallery();
                PMethod.Hit(this, $"底库已清空（移除 {cleared} 人）");
                RefreshList();
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, "清空底库失败：" + ex.Message, ColorType.Error);
            }
        }
    }
}
