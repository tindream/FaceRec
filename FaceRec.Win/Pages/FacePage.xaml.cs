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

using FaceRec.Core;

namespace FaceRec.Win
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
        /// <summary>与 faces 一一对应的静默活体结果；未评估时为 null</summary>
        private List<LivenessResult> livenesses;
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
        /// <summary>枚举到的摄像头列表，索引与 OpenCV DSHOW 设备序号一致</summary>
        private List<CameraDevice> cameraDevices = new List<CameraDevice>();
        /// <summary>重建下拉列表时挡掉 SelectionChanged 自触发</summary>
        private bool loadingCameras;
        /// <summary>异步打开摄像头的序号：关闭/切换设备后自增，作废在途的打开结果</summary>
        private int cameraOpenSeq;
        private bool cameraOpening;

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
            LoadCameraDevices();
            LoadTypeOptions();
            // 同步初始阈值文案（ValueChanged 在 InitializeComponent 期间被 null 判断挡掉了）
            OnThresholdChanged(null, null);
            OnLivenessChanged(null, null);
            UpdateStats();
            UpdateResultInfo();
        }

        #region 状态与绘制
        private bool LivenessEnabled => cbLiveness != null && cbLiveness.IsChecked == true;
        private float LivenessThreshold => slLiveness != null ? (float)slLiveness.Value : FaceContext.DefaultLivenessThreshold;
        private LivenessResult LivenessAt(int i) => livenesses != null && i >= 0 && i < livenesses.Count ? livenesses[i] : null;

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
                tbHint.Text = "模型加载失败：" + error + "\n请确认 Models 目录下的 det_10g.onnx 与 w600k_r50.onnx 完整。";
                return false;
            }
            if (engine.Liveness == null)
            {
                if (cbLiveness != null && cbLiveness.IsChecked == true) cbLiveness.IsChecked = false;
                if (tbLiveness != null)
                    tbLiveness.Text = "活体模型未加载：" + (engine.LivenessError ?? "缺少 minifasnet_v2.onnx") + "\n检测 / 识别仍可用，但无法做活体校验。";
            }
            return true;
        }

        /// <summary>批量评估当前图上的人脸活体（在后台线程调用）。</summary>
        private static List<LivenessResult> EvaluateLiveness(FaceEngine engine, Bitmap bmp, IList<FaceBox> list, out double totalMs)
        {
            var result = new List<LivenessResult>(list.Count);
            double total = 0;
            foreach (var f in list)
            {
                var r = engine.EvaluateLiveness(bmp, f, out double ms);
                total += ms;
                result.Add(r);
            }
            totalMs = total;
            return result;
        }

        private string LivenessHintLine(List<LivenessResult> results, double totalMs)
        {
            if (results == null) return "";
            float th = LivenessThreshold;
            int pass = 0;
            foreach (var r in results) if (r != null && r.LiveScore >= th) pass++;
            string text = $"\n活体：{pass}/{results.Count} 张通过（阈值 {th:0.00}，耗时 {totalMs:F1} ms）。";
            if (pass < results.Count) text += "未通过人脸已拒绝匹配/注册（照片、屏幕翻拍会被拦）。";
            return text;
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
            livenesses = null;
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
            bool liveOn = LivenessEnabled;
            float liveTh = LivenessThreshold;
            for (int i = 0; i < faces.Count; i++)
            {
                string prefix = i == selectedIndex ? "★ " : "";
                var live = liveOn ? LivenessAt(i) : null;
                bool liveBlocked = live != null && live.LiveScore < liveTh;
                string liveTag = live == null ? "" : (liveBlocked ? $"非活体{live.LiveScore:0.00} " : $"活体{live.LiveScore:0.00} ");
                if (liveBlocked)
                {
                    // 非活体：不显示身份，直接拒绝识别
                    labels.Add(new FaceLabel { Text = $"{prefix}人脸{i + 1} {liveTag}拒绝识别", Color = FaceDraw.RejectColor });
                    continue;
                }
                if (!recognized || topMatches == null || i >= topMatches.Count)
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}人脸{i + 1} {faces[i].Score:0.00} {liveTag}".TrimEnd(), Color = FaceDraw.DetectColor });
                    continue;
                }
                var m = topMatches[i];
                if (m == null || m.Count == 0)
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}{liveTag}未识别", Color = FaceDraw.RejectColor });
                }
                else if (m[0].Score >= threshold)
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}{liveTag}{MatchName(m[0])} {m[0].Score:0.000}", Color = FaceDraw.MatchColor });
                }
                else
                {
                    labels.Add(new FaceLabel { Text = $"{prefix}{liveTag}未识别（最高 {MatchName(m[0])} {m[0].Score:0.000}）", Color = FaceDraw.RejectColor });
                }
            }
            return labels;
        }

        private string FaceItemText(int i)
        {
            var f = faces[i];
            string text = $"人脸{i + 1} · 得分 {f.Score:0.00} · {f.Width:0}×{f.Height:0}";
            var live = LivenessEnabled ? LivenessAt(i) : null;
            if (live != null)
            {
                text += live.LiveScore >= LivenessThreshold
                    ? $" · 活体 {live.LiveScore:0.00}"
                    : $" · 非活体 {live.LiveScore:0.00}";
            }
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
            bool liveOn = LivenessEnabled;
            float liveTh = LivenessThreshold;
            if (!recognized)
            {
                lbMatches.Items.Clear();
                if (workingBitmap == null) { tbResult.Text = "识别结果：尚未加载图像"; return; }
                if (faces.Count == 0) { tbResult.Text = "检测结果：未检测到人脸"; return; }
                string text = $"已检测到 {faces.Count} 张人脸。点「识别」与底库做 1:N 比对。";
                if (liveOn && livenesses != null)
                {
                    int lp = 0;
                    foreach (var r in livenesses) if (r != null && r.LiveScore >= liveTh) lp++;
                    text = $"已检测到 {faces.Count} 张人脸，活体通过 {lp}/{faces.Count}（阈值 {liveTh:0.00}）。\n点「识别」与底库做 1:N 比对。";
                    if (lp < faces.Count) text += "\n非活体人脸（照片/屏幕翻拍）在识别与注册时会被拒绝。";
                }
                else if (liveOn && livenesses == null) text += "\n活体检测将在识别 / 注册时自动执行。";
                tbResult.Text = text;
                return;
            }
            if (selectedIndex < 0 || selectedIndex >= faces.Count)
            {
                tbResult.Text = "识别结果：未选中人脸";
                lbMatches.Items.Clear();
                return;
            }
            string idxInfo = faces.Count > 1 ? $"（当前人脸 {selectedIndex + 1}/{faces.Count}）" : "";
            var live = liveOn ? LivenessAt(selectedIndex) : null;
            if (live != null && live.LiveScore < liveTh)
            {
                // 活体不通过：fail-closed，不返回身份与候选
                tbResult.Text = $"识别结果{idxInfo}：非活体（活体分 {live.LiveScore:0.00} < 阈值 {liveTh:0.00}），已拒绝 1:N 匹配\n" +
                                "疑似打印照片 / 屏幕翻拍；请用真实人脸重拍后再检测 / 识别。";
                lbMatches.Items.Clear();
                return;
            }
            string liveNote = live != null ? $"\n活体检测：通过（{live.LiveScore:0.00} ≥ 阈值 {liveTh:0.00}）" : "";
            var m = topMatches != null && selectedIndex < topMatches.Count ? topMatches[selectedIndex] : null;
            if (m == null || m.Count == 0)
            {
                tbResult.Text = $"识别结果{idxInfo}：底库为空，请先注册人员。{liveNote}";
            }
            else if (m[0].Score >= threshold)
            {
                tbResult.Text = $"识别结果{idxInfo}：是【{MatchName(m[0])}】（编号 {m[0].PersonId}）\n相似度 {m[0].Score:0.000} ≥ 阈值 {threshold:0.00}{liveNote}";
            }
            else
            {
                tbResult.Text = $"识别结果{idxInfo}：未匹配到已注册人员\n最高候选【{MatchName(m[0])}】{m[0].Score:0.000} < 阈值 {threshold:0.00}{liveNote}";
            }
            lbMatches.Items.Clear();
            if (m != null)
            {
                for (int i = 0; i < m.Count; i++)
                {
                    lbMatches.Items.Add($"{i + 1}. {MatchName(m[i])}（编号 {m[i].PersonId}） {m[i].Score:0.000}");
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
            LoadTypeOptions();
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

        /// <summary>注册时选择的分类：「未分类」/空 → ""（入库存空，界面按未分类展示），其余取下拉/输入文本。</summary>
        private string SelectedType
        {
            get
            {
                string t = (cbType?.Text ?? "").Trim();
                return t.Length == 0 || string.Equals(t, "未分类", StringComparison.OrdinalIgnoreCase) ? "" : t;
            }
        }

        /// <summary>底库已有分类（Type）填入下拉，首项固定「未分类」；保留当前输入的分类文本。</summary>
        private void LoadTypeOptions()
        {
            if (cbType == null) return;
            string keep = (cbType.Text ?? "").Trim();
            if (keep.Length == 0) keep = "未分类";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "未分类" };
            var others = new List<string>();
            if (gallery != null)
            {
                foreach (var p in gallery.People)
                {
                    string t = (p.Type ?? "").Trim();
                    if (t.Length > 0 && seen.Add(t)) others.Add(t);
                }
            }
            others.Sort(StringComparer.OrdinalIgnoreCase);
            cbType.Items.Clear();
            cbType.Items.Add("未分类");
            foreach (var t in others) cbType.Items.Add(t);
            cbType.Text = keep;
        }

        /// <summary>识别结果里的人员显示名：有分类时带 [分类] 前缀。</summary>
        private static string MatchName(FaceMatch m)
        {
            return m == null ? "" : (string.IsNullOrEmpty(m.Type) ? m.Name : $"[{m.Type}] {m.Name}");
        }

        private CameraDevice SelectedCamera =>
            cbCamera != null && cbCamera.SelectedIndex >= 0 && cbCamera.SelectedIndex < cameraDevices.Count
                ? cameraDevices[cbCamera.SelectedIndex]
                : null;

        /// <summary>重新枚举摄像头并填下拉框；优先选中 preferName（为空则用上次保存的选择，再退回第一个）。</summary>
        private void LoadCameraDevices(string preferName = null)
        {
            loadingCameras = true;
            try
            {
                cameraDevices = new List<CameraDevice>(CameraSession.ListDevices());
                cbCamera.Items.Clear();
                foreach (var d in cameraDevices) cbCamera.Items.Add(d.Name);
                string want = string.IsNullOrEmpty(preferName) ? CameraPreferences.Load() : preferName;
                int select = -1;
                if (!string.IsNullOrEmpty(want))
                {
                    for (int i = 0; i < cameraDevices.Count; i++)
                    {
                        if (string.Equals(cameraDevices[i].Name, want, StringComparison.OrdinalIgnoreCase)) { select = i; break; }
                    }
                }
                if (select < 0 && cameraDevices.Count > 0) select = 0;
                cbCamera.SelectedIndex = select;
            }
            finally
            {
                loadingCameras = false;
            }
        }

        private void OnCameraSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loadingCameras || cbCamera == null) return;
            var dev = SelectedCamera;
            if (dev == null) return;
            CameraPreferences.Save(dev.Name);
            // 预览中切换设备：直接改开新选的摄像头
            if (camera != null && camera.IsOpen || cameraOpening) _ = StartCameraAsync(dev);
        }

        private void ToRefreshCameras(object sender, RoutedEventArgs e)
        {
            if (busy || cameraOpening) return;
            string keep = SelectedCamera?.Name;
            if (camera != null && camera.IsOpen || cameraOpening) StopCamera(true);
            LoadCameraDevices(keep);
            if (cameraDevices.Count == 0)
            {
                tbHint.Text = "未检测到摄像头设备。若外接摄像头刚插入，请稍等几秒再点「刷新摄像头列表」。";
            }
            else
            {
                var names = new List<string>();
                foreach (var d in cameraDevices) names.Add(d.Name);
                tbHint.Text = $"检测到 {cameraDevices.Count} 个摄像头：{string.Join("、", names)}";
            }
        }

        /// <summary>后台线程打开摄像头（探测后端 + 有效帧较耗时），打开期间禁用按钮并显示进度提示。</summary>
        private async Task StartCameraAsync(CameraDevice dev)
        {
            StopCamera(false);
            int seq = ++cameraOpenSeq;
            cameraOpening = true;
            if (btCamera != null) btCamera.IsEnabled = false;
            tbHint.Text = $"正在打开摄像头「{dev.Name}」…";
            var cam = new CameraSession();
            string error = null;
            await Task.Run(() => { cam.Open(dev.Index, out error); });
            if (seq != cameraOpenSeq)
            {
                cam.Dispose();
                return;
            }
            cameraOpening = false;
            if (btCamera != null) btCamera.IsEnabled = true;
            if (!string.IsNullOrEmpty(error))
            {
                cam.Dispose();
                // 热插拔后设备序号可能变化：重新枚举一次供用户重选
                LoadCameraDevices(dev.Name);
                PMethod.Hit(this, $"打开摄像头「{dev.Name}」失败：{error}", ColorType.Warn);
                tbHint.Text = $"打开摄像头「{dev.Name}」失败：{error}\n请关闭占用摄像头的程序（如 Windows 相机 / 设置）后重试，或重新选择摄像头 / 改用「打开图片」。";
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
            tbHint.Text = $"摄像头「{dev.Name}」已打开（{cam.FrameWidth}×{cam.FrameHeight}，{cam.ApiName}），预览中。点「拍照并识别」冻结当前画面并自动识别人脸。";
        }

        private void ToToggleCamera(object sender, RoutedEventArgs e)
        {
            if (busy || cameraOpening) return;
            if (camera != null && camera.IsOpen)
            {
                StopCamera(true);
                tbHint.Text = "摄像头已关闭。";
                return;
            }
            if (cameraDevices.Count == 0) LoadCameraDevices(SelectedCamera?.Name);
            var dev = SelectedCamera;
            if (dev == null)
            {
                PMethod.Hit(this, "未检测到可用摄像头，请确认设备已连接后点「刷新摄像头列表」", ColorType.Warn);
                tbHint.Text = "未检测到可用摄像头。\n可用「打开图片」走同样的检测 / 识别 / 注册流程。";
                return;
            }
            _ = StartCameraAsync(dev);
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
            cameraOpenSeq++;
            cameraOpening = false;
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
            if (btCamera != null)
            {
                btCamera.IsEnabled = true;
                btCamera.Content = "打开摄像头";
            }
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
                livenesses = null;
                double liveMs = 0;
                if (faces.Count > 0 && LivenessEnabled && engine.Liveness != null)
                {
                    var liveList = faces;
                    livenesses = await Task.Run(() => EvaluateLiveness(engine, bmp, liveList, out liveMs));
                }
                selectedIndex = faces.Count > 0 ? LargestFaceIndex(faces) : -1;
                UpdateFaceList();
                RefreshDisplay();
                UpdateResultInfo();
                tbHint.Text = $"检测到 {faces.Count} 张人脸，耗时 {result.ElapsedMs:F1} ms（{engine.DeviceText}）。" +
                              (faces.Count == 0
                                  ? "可换一张更清晰、人脸更大的照片试试。"
                                  : "在右侧列表点选一张脸，填姓名可注册；点「识别」匹配底库。" +
                                    (livenesses != null ? LivenessHintLine(livenesses, liveMs) : ""));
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
                livenesses = null;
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
            bool liveOn = LivenessEnabled && engine.Liveness != null;
            var work = await Task.Run(() =>
            {
                var embs = new List<float[]>(currentFaces.Count);
                var matches = new List<List<FaceMatch>>(currentFaces.Count);
                List<LivenessResult> lives = liveOn ? new List<LivenessResult>(currentFaces.Count) : null;
                double embTotal = 0, searchTotal = 0, liveTotal = 0;
                foreach (var f in currentFaces)
                {
                    var emb = engine.Extract(bmp, f, out double embMs);
                    embTotal += embMs;
                    if (liveOn)
                    {
                        lives.Add(engine.EvaluateLiveness(bmp, f, out double liveMs));
                        liveTotal += liveMs;
                    }
                    var sw = Stopwatch.StartNew();
                    var top = gallery.Search(emb, 5, -1f);
                    searchTotal += sw.Elapsed.TotalMilliseconds;
                    embs.Add(emb);
                    matches.Add(top);
                }
                return (embs, matches, embTotal, searchTotal, lives, liveTotal);
            });

            embeddings = work.embs;
            topMatches = work.matches;
            livenesses = work.lives;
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
            string liveText = "";
            if (LivenessEnabled)
                liveText = work.lives != null ? LivenessHintLine(work.lives, work.liveTotal) : "\n活体模型未加载：" + engine.LivenessError;
            tbHint.Text = $"识别完成：{faces.Count} 张脸，命中 {hit} 张。\n" +
                          $"检测 {detectText}，特征 {work.embTotal:F1} ms（{work.embTotal / currentFaces.Count:F1} ms/张），" +
                          $"检索 {work.searchTotal:F2} ms（底库 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条，{engine.DeviceText}）。{liveText}";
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
                string type = SelectedType;
                string typeLabel = type.Length == 0 ? "未分类" : type;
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
                    livenesses = null;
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

                // 活体校验：启用时非活体拒绝入库（同名追加样脸也不行）；没有现成结果就补算选中这张
                if (LivenessEnabled)
                {
                    var live = LivenessAt(idx);
                    if (live == null)
                    {
                        var f2 = face;
                        live = await Task.Run(() => engine.EvaluateLiveness(bmp, f2, out _));
                        if (livenesses == null || livenesses.Count != faces.Count)
                            livenesses = new List<LivenessResult>(new LivenessResult[faces.Count]);
                        livenesses[idx] = live;
                        UpdateFaceList();
                        RefreshDisplay();
                    }
                    if (live.LiveScore < LivenessThreshold)
                    {
                        string msg = $"活体检测未通过（活体分 {live.LiveScore:0.00} < 阈值 {LivenessThreshold:0.00}），已拒绝注册。";
                        PMethod.Hit(this, msg, ColorType.Warn);
                        tbHint.Text = "注册被拒绝：" + msg + "\n照片 / 屏幕翻拍不能入库；请用真实人脸照片或现场摄像头采集。";
                        UpdateResultInfo();
                        return;
                    }
                }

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

                // 同分类同名人员已存在 → 追加样脸（分类不同视为不同人员）
                var sameName = gallery.FindByTypeAndName(type, name);
                if (sameName != null)
                {
                    using (var thumb = engine.AlignFace(bmp, face))
                    {
                        gallery.AddEmbedding(sameName, emb, thumb);
                    }
                    tbHint.Text = $"已为【[{typeLabel}] {sameName.Name}】（编号 {sameName.Id}）追加样脸，现共 {sameName.SampleCount} 条特征。";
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
                        $"这张人脸与底库已有人员【{MatchName(dup[0])}】相似度 {dup[0].Score:0.000}，可能是同一人。\n\n" +
                        $"点「是」：仍然作为新人员【[{typeLabel}] {name}】注册。\n点「否」：取消（若要给【{MatchName(dup[0])}】追加样脸，请把分类和姓名改成相同再注册）。",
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
                    person = gallery.Add(type, name, emb, workingSource, thumb);
                }
                tbHint.Text = $"已注册【[{typeLabel}] {person.Name}】（编号 {person.Id}），底库现有 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征。";
                PMethod.Hit(this, "注册成功：" + (type.Length == 0 ? person.Name : $"[{type}] {person.Name}"));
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

        private void OnLivenessToggle(object sender, RoutedEventArgs e)
        {
            // InitializeComponent 期间（IsChecked="True" 触发 Checked）控件字段尚未全部就绪
            if (cbLiveness == null || lbFaces == null || tbResult == null || slLiveness == null) return;
            UpdateFaceList();
            RefreshDisplay();
            UpdateResultInfo();
            if (busy) return;
            // 勾上活体但当前人脸还没算过 → 后台补算一次
            if (LivenessEnabled && faces.Count > 0 && workingBitmap != null
                && (livenesses == null || livenesses.Count != faces.Count))
            {
                _ = EvaluateLivenessForCurrentAsync();
            }
        }

        /// <summary>勾上活体后对当前已检测人脸补算一次（不重做检测 / 识别）</summary>
        private async Task EvaluateLivenessForCurrentAsync()
        {
            if (busy) return;
            busy = true;
            try
            {
                if (!EnsureEngine(out FaceEngine engine)) return;
                if (engine.Liveness == null)
                {
                    if (cbLiveness.IsChecked == true) cbLiveness.IsChecked = false;
                    PMethod.Hit(this, "活体模型未加载：" + engine.LivenessError, ColorType.Warn);
                    UpdateFaceList();
                    RefreshDisplay();
                    UpdateResultInfo();
                    return;
                }
                var bmp = workingBitmap;
                var list = faces;
                if (bmp == null || list.Count == 0) return;
                var res = await Task.Run(() => EvaluateLiveness(engine, bmp, list, out _));
                if (ReferenceEquals(bmp, workingBitmap) && ReferenceEquals(list, faces)) livenesses = res;
                UpdateFaceList();
                RefreshDisplay();
                UpdateResultInfo();
            }
            catch (Exception ex)
            {
                tbHint.Text = "活体检测出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }

        private void OnLivenessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (tbLiveness == null || slLiveness == null) return;
            float th = (float)slLiveness.Value;
            tbLiveness.Text = $"活体阈值：{th:0.00}（真实人脸概率 ≥ 阈值才放行；照片 / 屏幕翻拍低于阈值，建议 0.55~0.75）";
            if (faces.Count == 0) return;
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
