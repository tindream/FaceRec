using Paway.WPF;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FaceRec
{
    /// <summary>
    /// 人脸注册与识别页：InsightFace 1:N 完整流程。
    /// <para>打开图片 / 摄像头拍照 → SCRFD 检测（框 + 5 点关键点）→ ArcFace 对齐提取 512 维特征 →
    /// 选中人脸填姓名写入底库（同名追加样脸）→ 换照片做 1:N 检索（阈值可调，改阈值直接用缓存结果重判，不重复推理）。</para>
    /// </summary>
    public partial class FacePage : Page
    {
        private FaceGallery gallery;
        private string galleryError;

        /// <summary>当前正在处理的原始位图（图片或拍照帧）</summary>
        private Bitmap workingBitmap;
        /// <summary>注册时记到 GalleryPerson.Source 里的来源（文件名 / "摄像头拍照"）</summary>
        private string workingSource = "";
        private List<FaceBox> faces = new List<FaceBox>();
        /// <summary>与 faces 一一对应的 512 维特征，未识别时为 null</summary>
        private List<float[]> embeddings;
        /// <summary>与 faces 一一对应的 Top5 候选（不按阈值过滤，改阈值时直接重判）</summary>
        private List<List<FaceMatch>> topMatches;
        private bool recognized;
        private int selectedIndex = -1;
        private bool busy;
        /// <summary>重建列表/改选中项时挡掉 SelectionChanged 自触发</summary>
        private bool suppressSelection;

        private CameraSession camera;
        private DispatcherTimer previewTimer;
        /// <summary>预览最新一帧（拍照时复制一份作为工作图）</summary>
        private Bitmap previewFrame;

        public FacePage()
        {
            // 字段都在 InitializeComponent 之前就绪：XAML 里控件事件可能在初始化期间触发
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
            // 同步初始阈值文案（ValueChanged 在 InitializeComponent 期间被 null 判断挡掉了）
            OnThresholdChanged(null, null);
            UpdateStats();
            UpdateResultInfo();
        }

        #region 状态与绘制
        private void UpdateStats()
        {
            if (gallery == null)
            {
                tbStats.Text = "底库不可用：" + galleryError;
                return;
            }
            string folder = gallery.Folder;
            if (folder.Length > 48) folder = "…" + folder.Substring(folder.Length - 46);
            tbStats.Text = $"底库：{gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征\n目录：{folder}";
        }

        private bool RequireImage()
        {
            if (workingBitmap != null) return true;
            PMethod.Hit(this, "请先打开图片或用摄像头拍照", ColorType.Warn);
            tbHint.Text = "当前没有图像：点「打开图片」或「打开摄像头」后「拍照并识别」。";
            return false;
        }

        private bool EnsureEngine(out FaceEngine engine)
        {
            bool useGpu = cbGpu != null && cbGpu.IsChecked == true;
            engine = FaceContext.TryGetEngine(useGpu, out string error);
            if (engine == null)
            {
                PMethod.Hit(this, "模型加载失败：" + error, ColorType.Error);
                tbHint.Text = "模型加载失败：" + error + "\n请确认 FaceRec\\Models 下的 det_10g.onnx 与 w600k_r50.onnx 完整。";
                return false;
            }
            return true;
        }

        private static int LargestFaceIndex(IList<FaceBox> list)
        {
            int best = -1;
            float bestArea = -1;
            for (int i = 0; i < list.Count; i++)
            {
                float a = list[i].Area;
                if (a > bestArea) { bestArea = a; best = i; }
            }
            return best;
        }

        private void SetWorkingBitmap(Bitmap bitmap, string source, string display)
        {
            workingBitmap?.Dispose();
            workingBitmap = bitmap;
            workingSource = source;
            faces = new List<FaceBox>();
            embeddings = null;
            topMatches = null;
            recognized = false;
            selectedIndex = -1;
            tbSource.Text = display;
            UpdateFaceList();
            RefreshDisplay();
            UpdateResultInfo();
        }

        /// <summary>把原图 + 当前人脸框/标签合成后显示（ToSource 会拷贝像素，合成位图可立即释放）</summary>
        private void RefreshDisplay()
        {
            if (workingBitmap == null)
            {
                image1.Source = null;
                return;
            }
            using (var composed = FaceDraw.Compose(workingBitmap, faces, BuildLabels(), selectedIndex))
            {
                image1.Source = composed.ToSource();
            }
        }

        private List<FaceLabel> BuildLabels()
        {
            var labels = new List<FaceLabel>(faces.Count);
            float threshold = (float)slThreshold.Value;
            for (int i = 0; i < faces.Count; i++)
            {
                string prefix = i == selectedIndex ? "★ " : "";
                if (!recognized || topMatches == null || i >= topMatches.Count)
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}人脸{i + 1} {faces[i].Score:0.00}", Color = FaceDraw.DetectColor });
                    continue;
                }
                var m = topMatches[i];
                if (m == null || m.Count == 0)
                {
                    labels.Add(new FaceLabel { Text = prefix + "未识别", Color = FaceDraw.RejectColor });
                }
                else if (m[0].Score >= threshold)
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}{m[0].Name} {m[0].Score:0.000}", Color = FaceDraw.MatchColor });
                }
                else
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}未识别（最高 {m[0].Name} {m[0].Score:0.000}）", Color = FaceDraw.RejectColor });
                }
            }
            return labels;
        }

        private string FaceItemText(int i)
        {
            var f = faces[i];
            string text = $"人脸{i + 1} · 得分 {f.Score:0.00} · {f.Width:0}×{f.Height:0}";
            if (recognized && topMatches != null && i < topMatches.Count && topMatches[i] != null && topMatches[i].Count > 0)
            {
                var m = topMatches[i][0];
                bool hit = m.Score >= (float)slThreshold.Value;
                text += hit ? $" · 命中 {m.Name} {m.Score:0.000}" : $" · 未命中 {m.Score:0.000}";
            }
            return text;
        }

        private void UpdateFaceList()
        {
            suppressSelection = true;
            lbFaces.Items.Clear();
            for (int i = 0; i < faces.Count; i++) lbFaces.Items.Add(FaceItemText(i));
            if (selectedIndex >= 0 && selectedIndex < lbFaces.Items.Count) lbFaces.SelectedIndex = selectedIndex;
            suppressSelection = false;
        }

        private void UpdateResultInfo()
        {
            float threshold = (float)slThreshold.Value;
            if (!recognized)
            {
                lbMatches.Items.Clear();
                if (workingBitmap == null) tbResult.Text = "识别结果：尚未加载图像";
                else if (faces.Count == 0) tbResult.Text = "检测结果：未检测到人脸";
                else tbResult.Text = $"已检测到 {faces.Count} 张人脸。点「识别」与底库做 1:N 比对。";
                return;
            }
            if (selectedIndex < 0 || selectedIndex >= faces.Count)
            {
                tbResult.Text = "识别结果：未选中人脸";
                lbMatches.Items.Clear();
                return;
            }
            var m = topMatches != null && selectedIndex < topMatches.Count ? topMatches[selectedIndex] : null;
            string idxInfo = faces.Count > 1 ? $"（当前人脸 {selectedIndex + 1}/{faces.Count}）" : "";
            if (m == null || m.Count == 0)
            {
                tbResult.Text = $"识别结果{idxInfo}：底库为空，请先注册人员。";
            }
            else if (m[0].Score >= threshold)
            {
                tbResult.Text = $"识别结果{idxInfo}：是【{m[0].Name}】（编号 {m[0].PersonId}）\n相似度 {m[0].Score:0.000} ≥ 阈值 {threshold:0.00}";
            }
            else
            {
                tbResult.Text = $"识别结果{idxInfo}：未匹配到已注册人员\n最高候选【{m[0].Name}】{m[0].Score:0.000} < 阈值 {threshold:0.00}";
            }
            lbMatches.Items.Clear();
            if (m != null)
            {
                for (int i = 0; i < m.Count; i++)
                {
                    lbMatches.Items.Add($"{i + 1}. {m[i].Name}（编号 {m[i].PersonId}） {m[i].Score:0.000}");
                }
            }
        }

        private void OnGalleryChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnGalleryChanged));
                return;
            }
            UpdateStats();
            // 别的页改了底库（删除/清空/注册）：已有特征不用重算，只重新检索并刷新画面
            if (embeddings != null && embeddings.Count == faces.Count && gallery != null)
            {
                RefreshMatchesFromGallery();
                UpdateFaceList();
                RefreshDisplay();
                UpdateResultInfo();
            }
        }

        private void RefreshMatchesFromGallery()
        {
            if (gallery == null || embeddings == null) return;
            var list = new List<List<FaceMatch>>(embeddings.Count);
            foreach (var emb in embeddings)
            {
                if (emb == null) { list.Add(new List<FaceMatch>()); continue; }
                list.Add(gallery.Search(emb, 5, -1f)); // 负分也保留，Top5 始终显示底库最近的人
            }
            topMatches = list;
            recognized = true;
        }
        #endregion

        #region 图像来源 / 摄像头
        private void ToOpenImage(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            if (!PMethod.OpenFile(out string file, "选择图片", FaceImage.ImageFilter)) return;
            try
            {
                StopCamera(false);
                var bmp = FaceImage.LoadBitmap(file);
                SetWorkingBitmap(bmp, Path.GetFileName(file), $"图片：{Path.GetFileName(file)}（{bmp.Width}×{bmp.Height}）");
                tbHint.Text = $"已加载 {Path.GetFileName(file)}。点「检测人脸」或直接「识别」。";
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, "打开图片失败：" + ex.Message, ColorType.Error);
                tbHint.Text = "打开图片失败：" + ex.Message;
            }
        }

        private void ToToggleCamera(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            if (camera != null && camera.IsOpen)
            {
                StopCamera(true);
                tbHint.Text = "摄像头已关闭。";
                return;
            }
            var cam = new CameraSession();
            if (!cam.Open(0, out string error))
            {
                cam.Dispose();
                PMethod.Hit(this, "打开摄像头失败：" + error, ColorType.Warn);
                tbHint.Text = "未检测到可用摄像头（" + error + "）。\n可用「打开图片」走同样的检测 / 识别 / 注册流程。";
                return;
            }
            camera = cam;
            previewFrame?.Dispose();
            previewFrame = null;
            previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            previewTimer.Tick += OnPreviewTick;
            previewTimer.Start();
            btCamera.Content = "关闭摄像头";
            btSnap.IsEnabled = true;
            tbHint.Text = $"摄像头已打开（{cam.FrameWidth}×{cam.FrameHeight}），预览中。点「拍照并识别」冻结当前画面并自动识别人脸。";
        }

        private void OnPreviewTick(object sender, EventArgs e)
        {
            if (camera == null || !camera.IsOpen) return;
            var frame = camera.Grab();
            if (frame == null) return;
            var old = previewFrame;
            previewFrame = frame;
            image1.Source = frame.ToSource(); // ToSource 拷像素，老的可以直接释放
            old?.Dispose();
        }

        /// <summary>停止预览并关闭摄像头；restoreWorkImage=true 时把画面切回当前工作图</summary>
        private void StopCamera(bool restoreWorkImage)
        {
            if (previewTimer != null)
            {
                previewTimer.Stop();
                previewTimer.Tick -= OnPreviewTick;
                previewTimer = null;
            }
            camera?.Dispose();
            camera = null;
            previewFrame?.Dispose();
            previewFrame = null;
            if (btCamera != null) btCamera.Content = "打开摄像头";
            if (btSnap != null) btSnap.IsEnabled = false;
            if (restoreWorkImage) RefreshDisplay();
        }

        private async void ToSnap(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            if (camera == null || !camera.IsOpen || previewFrame == null)
            {
                PMethod.Hit(this, "请先打开摄像头", ColorType.Warn);
                return;
            }
            var snap = FaceImage.Convert24(previewFrame);
            StopCamera(false);
            SetWorkingBitmap(snap, "摄像头拍照", $"摄像头拍照（{snap.Width}×{snap.Height}）");
            await RunRecognizeAsync();
        }
        #endregion

        #region 检测 / 识别 / 注册
        private async Task RunBusyAsync(Func<Task> action)
        {
            if (busy) return;
            busy = true;
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, ex.Message, ColorType.Error);
                tbHint.Text = "出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }

        private async void ToDetect(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            busy = true;
            try
            {
                if (!RequireImage()) return;
                if (!EnsureEngine(out FaceEngine engine)) return;
                var bmp = workingBitmap;
                var result = await Task.Run(() => engine.Detect(bmp));
                faces = result.Faces;
                embeddings = null;
                topMatches = null;
                recognized = false;
                selectedIndex = faces.Count > 0 ? LargestFaceIndex(faces) : -1;
                UpdateFaceList();
                RefreshDisplay();
                UpdateResultInfo();
                tbHint.Text = $"检测到 {faces.Count} 张人脸，耗时 {result.ElapsedMs:F1} ms（{engine.DeviceText}）。" +
                              (faces.Count == 0
                                  ? "可换一张更清晰、人脸更大的照片试试。"
                                  : "在右侧列表点选一张脸，填姓名可注册；点「识别」匹配底库。");
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, ex.Message, ColorType.Error);
                tbHint.Text = "检测出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }

        private async void ToRecognize(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            busy = true;
            try
            {
                await RunRecognizeCoreAsync();
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, ex.Message, ColorType.Error);
                tbHint.Text = "识别出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }

        private async Task RunRecognizeAsync()
        {
            busy = true;
            try
            {
                await RunRecognizeCoreAsync();
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, ex.Message, ColorType.Error);
                tbHint.Text = "识别出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }

        private async Task RunRecognizeCoreAsync()
        {
            if (!RequireImage()) return;
            if (!EnsureEngine(out FaceEngine engine)) return;
            if (gallery == null)
            {
                PMethod.Hit(this, "底库不可用：" + galleryError, ColorType.Error);
                return;
            }

            var bmp = workingBitmap;
            double detectMs = 0;
            if (faces.Count == 0)
            {
                var det = await Task.Run(() => engine.Detect(bmp));
                detectMs = det.ElapsedMs;
                faces = det.Faces;
                embeddings = null;
                topMatches = null;
                recognized = false;
                selectedIndex = faces.Count > 0 ? LargestFaceIndex(faces) : -1;
            }
            if (faces.Count == 0)
            {
                UpdateFaceList();
                RefreshDisplay();
                UpdateResultInfo();
                tbHint.Text = $"未检测到人脸（检测耗时 {detectMs:F1} ms，{engine.DeviceText}）。";
                return;
            }

            var currentFaces = faces;
            var work = await Task.Run(() =>
            {
                var embs = new List<float[]>(currentFaces.Count);
                var matches = new List<List<FaceMatch>>(currentFaces.Count);
                double embTotal = 0, searchTotal = 0;
                foreach (var f in currentFaces)
                {
                    var emb = engine.Extract(bmp, f, out double embMs);
                    embTotal += embMs;
                    var sw = Stopwatch.StartNew();
                    var top = gallery.Search(emb, 5, -1f);
                    searchTotal += sw.Elapsed.TotalMilliseconds;
                    embs.Add(emb);
                    matches.Add(top);
                }
                return (embs, matches, embTotal, searchTotal);
            });

            embeddings = work.embs;
            topMatches = work.matches;
            recognized = true;
            UpdateFaceList();
            RefreshDisplay();
            UpdateResultInfo();

            int hit = 0;
            float threshold = (float)slThreshold.Value;
            foreach (var m in topMatches)
            {
                if (m != null && m.Count > 0 && m[0].Score >= threshold) hit++;
            }
            string detectText = detectMs > 0 ? $"{detectMs:F1} ms" : "复用上次检测";
            tbHint.Text = $"识别完成：{faces.Count} 张脸，命中 {hit} 张。\n" +
                          $"检测 {detectText}，特征 {work.embTotal:F1} ms（{work.embTotal / currentFaces.Count:F1} ms/张），" +
                          $"检索 {work.searchTotal:F2} ms（底库 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条，{engine.DeviceText}）。";
        }

        private async void ToRegister(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            busy = true;
            try
            {
                if (!RequireImage()) return;
                if (!EnsureEngine(out FaceEngine engine)) return;
                if (gallery == null)
                {
                    PMethod.Hit(this, "底库不可用：" + galleryError, ColorType.Error);
                    return;
                }
                string name = (tbName.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    PMethod.Hit(this, "请先在左侧「姓名」里填写姓名或工号", ColorType.Warn);
                    tbName.Focus();
                    return;
                }

                var bmp = workingBitmap;
                if (faces.Count == 0)
                {
                    var det = await Task.Run(() => engine.Detect(bmp));
                    faces = det.Faces;
                    embeddings = null;
                    topMatches = null;
                    recognized = false;
                    selectedIndex = faces.Count > 0 ? LargestFaceIndex(faces) : -1;
                    UpdateFaceList();
                    RefreshDisplay();
                    UpdateResultInfo();
                    if (faces.Count == 0)
                    {
                        PMethod.Hit(this, "未检测到人脸，无法注册", ColorType.Warn);
                        tbHint.Text = "未检测到人脸，无法注册。请换一张人脸清晰的图片。";
                        return;
                    }
                }
                if (selectedIndex < 0 || selectedIndex >= faces.Count) selectedIndex = LargestFaceIndex(faces);
                int idx = selectedIndex;
                var face = faces[idx];

                // 复用已算过的特征；没有就现算（只算选中这一张）
                float[] emb = embeddings != null && embeddings.Count == faces.Count ? embeddings[idx] : null;
                if (emb == null)
                {
                    var computed = await Task.Run(() =>
                    {
                        var e = engine.Extract(bmp, face, out double ms);
                        return e;
                    });
                    emb = computed;
                    if (embeddings == null || embeddings.Count != faces.Count)
                    {
                        embeddings = new List<float[]>(new float[faces.Count][]);
                        for (int i = 0; i < faces.Count; i++) embeddings[i] = null;
                    }
                    embeddings[idx] = emb;
                }

                // 同名人员已存在 → 追加样脸
                var sameName = gallery.FindByName(name);
                if (sameName != null)
                {
                    using (var thumb = engine.AlignFace(bmp, face))
                    {
                        gallery.AddEmbedding(sameName, emb, thumb);
                    }
                    tbHint.Text = $"已为【{sameName.Name}】（编号 {sameName.Id}）追加样脸，现共 {sameName.SampleCount} 条特征。";
                    PMethod.Hit(this, tbHint.Text);
                    if (embeddings != null && embeddings.Count == faces.Count) RefreshMatchesFromGallery();
                    UpdateFaceList();
                    RefreshDisplay();
                    UpdateResultInfo();
                    return;
                }

                // 底库里有长得很像的其他人 → 疑似重复注册，二次确认
                var dup = gallery.Search(emb, 1, FaceContext.DuplicateThreshold);
                if (dup.Count > 0)
                {
                    var answer = MessageBox.Show(Window.GetWindow(this),
                        $"这张人脸与底库已有人员【{dup[0].Name}】相似度 {dup[0].Score:0.000}，可能是同一人。\n\n" +
                        $"点「是」：仍然作为新人员【{name}】注册。\n点「否」：取消（若要给【{dup[0].Name}】追加样脸，请把姓名改成同名再注册）。",
                        "疑似重复注册", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (answer != MessageBoxResult.Yes)
                    {
                        tbHint.Text = "已取消注册。";
                        return;
                    }
                }

                GalleryPerson person;
                using (var thumb = engine.AlignFace(bmp, face))
                {
                    person = gallery.Add(name, emb, workingSource, thumb);
                }
                tbHint.Text = $"已注册【{person.Name}】（编号 {person.Id}），底库现有 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征。";
                PMethod.Hit(this, "注册成功：" + person.Name);
                if (embeddings != null && embeddings.Count == faces.Count) RefreshMatchesFromGallery();
                UpdateFaceList();
                RefreshDisplay();
                UpdateResultInfo();
            }
            catch (Exception ex)
            {
                PMethod.Hit(this, ex.Message, ColorType.Error);
                tbHint.Text = "注册出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }
        #endregion

        #region 右侧面板事件
        private void OnFaceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressSelection) return;
            int idx = lbFaces.SelectedIndex;
            if (idx == selectedIndex) return;
            selectedIndex = idx;
            RefreshDisplay();
            UpdateResultInfo();
        }

        private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // InitializeComponent 期间 ValueChanged 可能先于控件字段赋值触发
            if (tbThreshold == null || slThreshold == null) return;
            float threshold = (float)slThreshold.Value;
            tbThreshold.Text = $"1:N 判定阈值：{threshold:0.00}（同人一般 0.6~0.8，异人 < 0.3）";
            if (faces.Count == 0) return;
            // 只重判已有候选，不重新推理
            UpdateFaceList();
            RefreshDisplay();
            UpdateResultInfo();
        }

        private async void ToToggleGpu(object sender, RoutedEventArgs e)
        {
            bool useGpu = cbGpu.IsChecked == true;
            if (busy)
            {
                cbGpu.IsChecked = !useGpu;
                return;
            }
            busy = true;
            try
            {
                tbHint.Text = useGpu ? "正在切换到 GPU (DirectML)…" : "正在切换到 CPU…";
                var sw = Stopwatch.StartNew();
                FaceEngine engine = null;
                string error = null;
                await Task.Run(() => { engine = FaceContext.TryGetEngine(useGpu, out error); });
                if (engine == null)
                {
                    PMethod.Hit(this, "切换推理设备失败：" + error, ColorType.Error);
                    tbHint.Text = "切换推理设备失败：" + error;
                    return;
                }
                tbHint.Text = $"推理设备已切换到 {engine.DeviceText}（重载 {sw.ElapsedMilliseconds} ms）。" +
                              (string.IsNullOrEmpty(engine.GpuFallbackReason) ? "" : "\n说明：" + engine.GpuFallbackReason) +
                              (engine.IsGpu ? "\n首次 GPU 推理要编译算子（可能 10~20 秒），之后检测约 75 ms、特征约 40 ms。" : "");
            }
            catch (Exception ex)
            {
                tbHint.Text = "切换推理设备出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }
        #endregion
    }
}
