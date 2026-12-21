using Microsoft.Win32;
using Paway.WPF;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using FaceRec.Core;

namespace FaceRec.Win
{
    /// <summary>
    /// 底库管理页：查看注册人员（缩略图/编号/样脸数/时间/来源）、删除、清空、更换底库目录、重载；
    /// 底部附 1:N 检索压测（随机 512 维特征生成 N 人底库，统计建索引与 Top5 检索耗时）。
    /// </summary>
    public partial class GalleryPage : Page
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
            public string TypeText => string.IsNullOrEmpty(Person.Type) ? "未分类" : Person.Type;
            public string Title => string.IsNullOrEmpty(Person.Type) ? $"{Person.Name}（编号 {Person.Id}）" : $"[{Person.Type}] {Person.Name}（编号 {Person.Id}）";
            public string Detail => $"类型 {TypeText} · 样脸 {Person.SampleCount} 条 · 注册 {Person.CreatedLocal:yyyy-MM-dd HH:mm} · 来源 {(string.IsNullOrEmpty(Person.Source) ? "-" : Person.Source)}";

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

        private FaceGallery gallery;
        private string galleryError;
        private int selectedPersonId = -1;
        private bool benchRunning;
        /// <summary>当前筛选的类型，空串 = 全部</summary>
        private string typeFilter = "";
        /// <summary>当前按姓名搜索的关键字，空串 = 不过滤</summary>
        private string nameFilter = "";
        /// <summary>重建类型下拉时挡掉 SelectionChanged 自触发</summary>
        private bool suppressTypeFilter;

        public GalleryPage()
        {
            try
            {
                gallery = FaceContext.Gallery;
                gallery.Changed += OnGalleryChanged;
            }
            catch (Exception ex)
            {
                galleryError = ex.Message;
            }
            InitializeComponent();
            cbBenchSize.Items.Add("1,000 人");
            cbBenchSize.Items.Add("10,000 人");
            cbBenchSize.Items.Add("50,000 人");
            cbBenchSize.SelectedIndex = 1;
            RefreshList();
        }

        private void OnGalleryChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnGalleryChanged));
                return;
            }
            RefreshList();
        }

        private void RefreshList()
        {
            if (gallery == null)
            {
                tbSummary.Text = "底库不可用：" + galleryError;
                tbFolder.Text = "";
                lbPeople.ItemsSource = null;
                return;
            }
            // 类型筛选下拉：全部类型 + 底库中实际存在的类型
            var types = gallery.People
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

            var list = new List<GalleryItem>(gallery.PersonCount);
            string kw = (nameFilter ?? "").Trim();
            foreach (var p in gallery.People)
            {
                if (typeFilter.Length > 0)
                {
                    string pt = string.IsNullOrWhiteSpace(p.Type) ? "未分类" : p.Type;
                    if (!string.Equals(pt, typeFilter, StringComparison.OrdinalIgnoreCase)) continue;
                }
                if (kw.Length > 0 && (string.IsNullOrEmpty(p.Name) || p.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                list.Add(new GalleryItem { Person = p, ThumbPath = gallery.ThumbPath(p) });
            }
            lbPeople.ItemsSource = list;
            if (selectedPersonId >= 0)
            {
                var hit = list.FirstOrDefault(c => c.Person.Id == selectedPersonId);
                if (hit != null) lbPeople.SelectedItem = hit;
            }

            long size = 0;
            try { var fi = new FileInfo(gallery.GalleryFile); if (fi.Exists) size = fi.Length; } catch { }
            string summary = $"底库：{gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征 · 特征文件 {size / 1048576.0:F2} MB";
            if (typeFilter.Length > 0 && kw.Length > 0)
                summary += $" · 筛选 [{typeFilter}] + 搜索「{kw}」{list.Count} 人";
            else if (typeFilter.Length > 0) summary += $" · 筛选 [{typeFilter}] {list.Count} 人";
            else if (kw.Length > 0) summary += $" · 搜索「{kw}」{list.Count} 人";
            else if (types.Count > 0)
            {
                var parts = types.Select(t => $"{t} {gallery.People.Count(p => (string.IsNullOrWhiteSpace(p.Type) ? "未分类" : p.Type) == t)} 人");
                summary += " · " + string.Join(" / ", parts);
            }
            tbSummary.Text = summary;
            tbFolder.Text = "目录：" + gallery.Folder;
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

        private void ToReload(object sender, RoutedEventArgs e)
        {
            if (gallery == null) return;
            try
            {
                gallery.Load();
                RefreshList();
                PMethod.Hit(this, "已重新加载底库");
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, "加载底库失败：" + ex.Message, ColorType.Error);
                tbSummary.Text = "加载底库失败：" + ex.Message;
            }
        }

        private void ToSwitchFolder(object sender, RoutedEventArgs e)
        {
            if (gallery == null) return;
            var dlg = new OpenFolderDialog
            {
                Title = "选择底库目录（不存在会自动创建）",
                InitialDirectory = Directory.Exists(gallery.Folder) ? gallery.Folder : AppContext.BaseDirectory,
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                gallery.SwitchFolder(dlg.FolderName);
                selectedPersonId = -1;
                RefreshList();
                tbSummary.Text += " · 已切换目录";
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, "切换底库目录失败：" + ex.Message, ColorType.Error);
            }
        }

        private void ToRemoveSelected(object sender, RoutedEventArgs e)
        {
            if (gallery == null) return;
            var item = lbPeople.SelectedItem as GalleryItem;
            if (item == null)
            {
                PMethod.Hit(this, "请先在列表里选中要删除的人员", ColorType.Warn);
                return;
            }
            var answer = MessageBox.Show(Window.GetWindow(this),
                $"确定从底库删除【{item.Person.Name}】（编号 {item.Person.Id}，样脸 {item.Person.SampleCount} 条）？\n删除后其缩略图与特征一起移除，不可恢复。",
                "删除人员", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            if (gallery.Remove(item.Person.Id))
            {
                selectedPersonId = -1;
                PMethod.Hit(this, $"已删除【{item.Person.Name}】");
            }
        }

        private void ToClearAll(object sender, RoutedEventArgs e)
        {
            if (gallery == null) return;
            if (gallery.PersonCount == 0)
            {
                PMethod.Hit(this, "底库已经是空的", ColorType.Warn);
                return;
            }
            var answer = MessageBox.Show(Window.GetWindow(this),
                $"确定清空底库全部 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征？\n此操作不可恢复。",
                "清空底库", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            gallery.Clear();
            selectedPersonId = -1;
            PMethod.Hit(this, "底库已清空");
        }

        private async void ToBenchmark(object sender, RoutedEventArgs e)
        {
            if (benchRunning) return;
            int n = cbBenchSize.SelectedIndex == 0 ? 1000 : (cbBenchSize.SelectedIndex == 2 ? 50000 : 10000);
            benchRunning = true;
            tbBench.Text = $"正在生成 {n:N0} 条 512 维随机特征并建索引…";
            try
            {
                var text = await Task.Run(() => RunBenchmark(n, 100));
                tbBench.Text = text;
            }
            catch (Exception ex)
            {
                tbBench.Text = "压测失败：" + ex.Message;
            }
            finally
            {
                benchRunning = false;
            }
        }

        private static string RunBenchmark(int n, int queryCount)
        {
            const int dim = 512;
            var rnd = new Random(20261219);
            var vectors = new List<float[]>(n);
            for (int i = 0; i < n; i++)
            {
                var v = new float[dim];
                for (int k = 0; k < dim; k++) v[k] = (float)(rnd.NextDouble() * 2 - 1);
                vectors.Add(FlatIndex.NormalizeCopy(v));
            }
            var index = new FlatIndex(dim);
            var sw = Stopwatch.StartNew();
            index.Build(vectors);
            double buildMs = sw.Elapsed.TotalMilliseconds;

            var queries = new List<float[]>(queryCount);
            for (int i = 0; i < queryCount; i++)
            {
                var v = new float[dim];
                for (int k = 0; k < dim; k++) v[k] = (float)(rnd.NextDouble() * 2 - 1);
                queries.Add(FlatIndex.NormalizeCopy(v));
            }
            var times = new List<double>(queryCount);
            foreach (var q in queries)
            {
                var qSw = Stopwatch.StartNew();
                var top = index.Search(q, 5);
                times.Add(qSw.Elapsed.TotalMilliseconds);
                if (top.Length != Math.Min(5, n)) throw new InvalidOperationException("Top5 结果数量异常");
            }
            times.Sort();
            double avg = times.Average();
            double p95 = times[Math.Min(times.Count - 1, (int)(times.Count * 0.95))];
            double max = times[times.Count - 1];
            double memory = n * (double)dim * 4 / 1048576.0;
            return $"{n:N0} 人 × {dim} 维（特征约 {memory:F1} MB）建索引 {buildMs:F1} ms；" +
                   $"{queryCount} 次 Top5 检索：平均 {avg:F3} ms，P95 {p95:F3} ms，最大 {max:F3} ms，约 {1000.0 / Math.Max(0.0001, avg):F0} 次/秒（单线程 SIMD）。" +
                   $"\n对应真实底库：1 万人 1 条特征约 20 MB；建库/加载一次性完成，之后每次识别只做一次特征提取 + 一次全库点积。";
        }
    }
}
