using FaceRec.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;

namespace FaceRec.Server
{
    /// <summary>服务端启动参数（命令行 --port / --cpu / --threshold 等）</summary>
    public sealed class ServerOptions
    {
        public string Bind = "0.0.0.0"; // 监听地址：0.0.0.0 所有网卡；127.0.0.1 / localhost 仅本机（配合 nginx 反代）
        public int Port = 8089;
        public int HttpsPort = 0;
        public string CertPath;
        public string CertPassword = "facetest";
        public bool UseGpu = true;
        public float Threshold = FaceContext.DefaultThreshold;
        public float LivenessThreshold = FaceContext.DefaultLivenessThreshold;
        public string ModelsDir;
        public string GalleryFolder;
        /// <summary>对外访问地址（可选，仅界面显示与一键复制；如 nginx 反代的 https://域名:9020/）</summary>
        public string PublicUrl;
    }

    /// <summary>业务错误（带 HTTP 状态码与返回体）</summary>
    public sealed class ApiException : Exception
    {
        public int Status { get; }
        public string Code { get; }
        public object Body { get; }

        public ApiException(int status, string code, string message, object body = null) : base(message)
        {
            Status = status;
            Code = code;
            Body = body;
        }
    }

    /// <summary>
    /// Web / 小程序后台：把 FaceRec.Win 的「检测 → 活体 → 特征 → 1:N 检索 → 注册」整条流程包成 JSON 接口。
    /// <para>引擎复用 FaceRec.Win/Method 下的同一份代码；识别会话线程安全（ONNX Runtime Run 可并发），
    /// 底库的读写与检索用 <see cref="gallerySync"/> 串行保护。</para>
    /// </summary>
    public sealed class FaceApiService : IDisposable
    {
        private readonly ServerOptions opt;
        private readonly FaceEngine engine;
        private readonly FaceGallery gallery;
        private readonly object gallerySync = new object();
        private readonly Action<HostLogLevel, string> log;
        /// <summary>识别日志按人员去重（30 秒内同一人只记录一次，避免实时检测每帧刷屏）。</summary>
        private readonly Dictionary<int, long> lastRecognizeLog = new Dictionary<int, long>();
        private readonly object recognizeLogSync = new object();
        private const long RecognizeLogIntervalMs = 30000;
        /// <summary>
        /// 推理互斥：ONNX Runtime 的 DirectML 会话不支持并发 Run（实测并发会 AccessViolationException 崩进程），
        /// 所以检测 / 活体 / 特征整段串行执行；单次约 0.15~0.3 s，个人/小规模场景足够。
        /// </summary>
        private readonly SemaphoreSlim inferGate = new SemaphoreSlim(1, 1);

        public string ModelsDir { get; }
        public string GalleryFolder { get; }
        public long WarmupMs { get; private set; }
        public string DeviceText => engine.DeviceText;
        public string GpuFallbackReason => engine.GpuFallbackReason;
        public bool LivenessAvailable => engine.Liveness != null;
        public string LivenessError => engine.LivenessError;
        public int PersonCountNow { get { lock (gallerySync) return gallery.PersonCount; } }
        public int EmbeddingCountNow { get { lock (gallerySync) return gallery.TotalEmbeddings; } }

        /// <summary>底库发生增删改（注册 / 追加 / 删除 / 清空）时触发，供后台管理界面刷新。</summary>
        public event Action GalleryChanged;

        private void OnGalleryChanged()
        {
            try { GalleryChanged?.Invoke(); }
            catch { }
        }

        /// <summary>后台底库管理：取当前人员快照（持锁拷贝列表，界面线程可安全遍历）。</summary>
        public List<GalleryPerson> SnapshotPeople()
        {
            lock (gallerySync)
            {
                return gallery.People.ToList();
            }
        }

        /// <summary>后台底库管理：某人缩略图文件路径（可能不存在）。</summary>
        public string GetThumbPath(GalleryPerson person)
        {
            if (person == null) return null;
            lock (gallerySync)
            {
                return gallery.ThumbPath(person);
            }
        }

        /// <summary>后台底库管理：按编号删除，返回是否删到（不抛 404，方便界面提示）。</summary>
        public bool RemovePersonForAdmin(int id)
        {
            lock (gallerySync)
            {
                return gallery.Remove(id);
            }
        }

        /// <summary>后台底库管理：清空底库，返回清空的人数。</summary>
        public int ClearGallery()
        {
            lock (gallerySync)
            {
                int n = gallery.PersonCount;
                gallery.Clear();
                return n;
            }
        }

        public FaceApiService(ServerOptions options, Action<HostLogLevel, string> log = null)
        {
            opt = options ?? throw new ArgumentNullException(nameof(options));
            this.log = log ?? ((l, m) => { });
            if (opt.Threshold <= 0f || opt.Threshold >= 1f) throw new ArgumentOutOfRangeException(nameof(options.Threshold), "识别阈值应在 0~1 之间");
            if (opt.LivenessThreshold <= 0f || opt.LivenessThreshold >= 1f) throw new ArgumentOutOfRangeException(nameof(options.LivenessThreshold), "活体阈值应在 0~1 之间");

            ModelsDir = string.IsNullOrWhiteSpace(opt.ModelsDir) ? ModelPaths.ResolveModelsDir() : Path.GetFullPath(opt.ModelsDir);
            ModelPaths.ValidateModels(ModelsDir);
            engine = new FaceEngine(ModelsDir, opt.UseGpu);

            GalleryFolder = string.IsNullOrWhiteSpace(opt.GalleryFolder) ? FaceGallery.DefaultFolder : Path.GetFullPath(opt.GalleryFolder);
            gallery = new FaceGallery(GalleryFolder);
            gallery.Changed += OnGalleryChanged;
            try
            {
                gallery.Load();
            }
            catch (Exception ex)
            {
                engine.Dispose();
                throw new InvalidOperationException("底库加载失败（" + gallery.GalleryFile + "）：" + ex.Message, ex);
            }
        }

        /// <summary>启动预热：让 ONNX 会话走一遍检测 / 特征 / 活体（GPU 首次编译可能较慢）。</summary>
        public void Warmup()
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var bmp = new Bitmap(640, 480, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(110, 110, 110));
                    engine.Detect(bmp);
                    var fake = new FaceBox
                    {
                        X1 = 220, Y1 = 120, X2 = 420, Y2 = 360, Score = 0.9f,
                        Landmarks = new[]
                        {
                            new PointF(280, 205), new PointF(360, 205), new PointF(320, 260),
                            new PointF(288, 312), new PointF(352, 312),
                        },
                    };
                    engine.Extract(bmp, fake, out _);
                    if (engine.Liveness != null) engine.EvaluateLiveness(bmp, fake, out _);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[warmup] " + ex.Message);
            }
            WarmupMs = sw.ElapsedMilliseconds;
        }

        #region 接口实现
        public object Health()
        {
            return new
            {
                ok = true,
                name = "FaceRec.Server",
                device = engine.DeviceText,
                isGpu = engine.IsGpu,
                gpuFallback = engine.GpuFallbackReason,
                livenessAvailable = engine.Liveness != null,
                livenessError = engine.LivenessError,
                threshold = opt.Threshold,
                livenessThreshold = opt.LivenessThreshold,
                duplicateThreshold = FaceContext.DuplicateThreshold,
                modelsDir = ModelsDir,
                warmupMs = WarmupMs,
                gallery = GalleryInfo(includeFolder: true),
            };
        }

        /// <summary>识别（1:N）。活体不通过时 fail-closed：不返回身份与候选。</summary>
        public object Recognize(byte[] imageBytes, bool livenessEnabled)
        {
            inferGate.Wait();
            try
            {
                return RecognizeCore(imageBytes, livenessEnabled);
            }
            finally
            {
                inferGate.Release();
            }
        }

        private object RecognizeCore(byte[] imageBytes, bool livenessEnabled)
        {
            var totalSw = Stopwatch.StartNew();
            using (var bmp = Decode(imageBytes))
            {
                int width = bmp.Width, height = bmp.Height;
                var det = engine.Detect(bmp);
                double detectMs = det.ElapsedMs;

                bool liveAvailable = engine.Liveness != null;
                string liveError = engine.LivenessError;
                bool liveActive = livenessEnabled && liveAvailable;
                float threshold = opt.Threshold;
                float liveThreshold = opt.LivenessThreshold;

                var outcomes = new List<FaceOutcome>(det.Faces.Count);
                double liveMsSum = 0, extractMsSum = 0, searchMsSum = 0;

                for (int i = 0; i < det.Faces.Count; i++)
                {
                    var f = det.Faces[i];
                    var o = new FaceOutcome { Index = i, Face = f, LivenessPassed = true };
                    if (liveActive)
                    {
                        try
                        {
                            var lr = engine.EvaluateLiveness(bmp, f, out double lms);
                            o.LivenessMs = lms;
                            liveMsSum += lms;
                            o.Liveness = lr.LiveScore;
                            o.LivenessPassed = lr.LiveScore >= liveThreshold;
                            o.Blocked = !o.LivenessPassed;
                        }
                        catch (Exception ex)
                        {
                            // 活体模型运行期异常：退化为不启用活体（与 WPF 端模型不可用时的行为一致）
                            liveActive = false;
                            liveAvailable = false;
                            liveError = "活体推理失败：" + ex.Message;
                        }
                    }
                    if (!o.Blocked)
                    {
                        o.Embedding = engine.Extract(bmp, f, out double ems);
                        o.ExtractMs = ems;
                        extractMsSum += ems;
                        var swSearch = Stopwatch.StartNew();
                        lock (gallerySync) o.Matches = gallery.Search(o.Embedding, 5, -1f);
                        swSearch.Stop();
                        o.SearchMs = swSearch.Elapsed.TotalMilliseconds;
                        searchMsSum += o.SearchMs;
                        o.Recognized = o.Matches.Count > 0 && o.Matches[0].Score >= threshold;
                    }
                    outcomes.Add(o);
                }

                int primaryIndex = outcomes.Count == 0 ? -1 : LargestIndex(det.Faces);
                var primary = primaryIndex >= 0 ? outcomes[primaryIndex] : null;
                LogRecognized(primary, liveActive);
                string summary = outcomes.Count == 0
                    ? "未检测到人脸"
                    : BuildSummary(primary, outcomes.Count, liveActive, liveThreshold, threshold);
                totalSw.Stop();

                return new
                {
                    ok = true,
                    summary,
                    width,
                    height,
                    device = engine.DeviceText,
                    gpuFallback = engine.GpuFallbackReason,
                    threshold,
                    livenessRequested = livenessEnabled,
                    livenessActive = liveActive,
                    livenessAvailable = liveAvailable,
                    livenessError = liveError,
                    livenessThreshold = liveThreshold,
                    primaryIndex,
                    timings = new
                    {
                        detectMs = R1(detectMs),
                        livenessMs = R1(liveMsSum),
                        extractMs = R1(extractMsSum),
                        searchMs = R2(searchMsSum),
                        totalMs = R1(totalSw.Elapsed.TotalMilliseconds),
                    },
                    gallery = GalleryInfo(includeFolder: false),
                    faces = outcomes.Select(o => new
                    {
                        index = o.Index,
                        box = new { x1 = R1(o.Face.X1), y1 = R1(o.Face.Y1), x2 = R1(o.Face.X2), y2 = R1(o.Face.Y2) },
                        score = R3(o.Face.Score),
                        landmarks = o.Face.Landmarks == null ? null : o.Face.Landmarks.Select(p => new { x = R1(p.X), y = R1(p.Y) }).ToArray(),
                        width = R1(o.Face.Width),
                        height = R1(o.Face.Height),
                        liveness = o.Liveness.HasValue ? (double?)R3(o.Liveness.Value) : null,
                        livenessPassed = o.LivenessPassed,
                        blockedByLiveness = o.Blocked,
                        livenessMs = R1(o.LivenessMs),
                        extractMs = R1(o.ExtractMs),
                        matches = o.Blocked ? new List<object>() : o.Matches.Select(m => (object)new
                        {
                            personId = m.PersonId,
                            name = m.Name,
                            type = m.Type ?? "",
                            score = R3(m.Score),
                        }).ToList(),
                        recognized = o.Recognized,
                        personId = o.Recognized ? (int?)o.Matches[0].PersonId : null,
                        name = o.Recognized ? o.Matches[0].Name : null,
                        type = o.Recognized ? (o.Matches[0].Type ?? "") : null,
                        matchScore = o.Recognized ? (double?)R3(o.Matches[0].Score) : null,
                    }).ToList(),
                };
            }
        }

        /// <summary>
        /// 注册：同名追加样脸；不同名但与已有人员相似 ≥ 0.55 时返回 needConfirm，需 force=1 再提交。
        /// 活体启用且不通过时拒绝（403 liveness_failed）。
        /// </summary>
        public object Register(byte[] imageBytes, string name, bool force, int faceIndex, bool livenessEnabled)
        {
            inferGate.Wait();
            try
            {
                return RegisterCore(imageBytes, name, force, faceIndex, livenessEnabled);
            }
            finally
            {
                inferGate.Release();
            }
        }

        private object RegisterCore(byte[] imageBytes, string name, bool force, int faceIndex, bool livenessEnabled)
        {
            var totalSw = Stopwatch.StartNew();
            name = (name ?? "").Trim();
            if (name.Length == 0)
                throw new ApiException(400, "name_required", "请填写姓名或工号");
            if (name.Length > 64)
                throw new ApiException(400, "name_too_long", "姓名过长（最多 64 个字符）");

            using (var bmp = Decode(imageBytes))
            {
                var det = engine.Detect(bmp);
                if (det.Faces.Count == 0)
                    throw new ApiException(400, "no_face", "未检测到人脸，无法注册。请换一张人脸清晰的图片。");

                int idx = (faceIndex >= 0 && faceIndex < det.Faces.Count) ? faceIndex : LargestIndex(det.Faces);
                var face = det.Faces[idx];

                double liveMs = 0;
                float? liveScore = null;
                bool liveAvailable = engine.Liveness != null;
                float liveThreshold = opt.LivenessThreshold;
                if (livenessEnabled && liveAvailable)
                {
                    try
                    {
                        var lr = engine.EvaluateLiveness(bmp, face, out liveMs);
                        liveScore = lr.LiveScore;
                        if (lr.LiveScore < liveThreshold)
                        {
                            string msg = $"活体检测未通过（活体分 {lr.LiveScore:0.00} < 阈值 {liveThreshold:0.00}），已拒绝注册。照片 / 屏幕翻拍不能入库。";
                            throw new ApiException(403, "liveness_failed", msg, new
                            {
                                ok = false,
                                code = "liveness_failed",
                                error = msg,
                                liveness = R3(lr.LiveScore),
                                livenessThreshold = liveThreshold,
                            });
                        }
                    }
                    catch (ApiException) { throw; }
                    catch (Exception) { liveAvailable = false; liveScore = null; }
                }

                var emb = engine.Extract(bmp, face, out double extractMs);
                string action;
                string message;
                FaceMatch duplicate = null;
                GalleryPerson person;

                lock (gallerySync)
                {
                    var sameName = gallery.FindByTypeAndName("", name);
                    if (sameName != null)
                    {
                        using (var thumb = engine.AlignFace(bmp, face))
                            gallery.AddEmbedding(sameName, emb, thumb);
                        person = sameName;
                        action = "appended";
                        message = $"已为【{sameName.Name}】（编号 {sameName.Id}）追加样脸，现共 {sameName.SampleCount} 条特征。";
                    }
                    else
                    {
                        var dup = gallery.Search(emb, 1, FaceContext.DuplicateThreshold);
                        if (dup.Count > 0 && !force)
                        {
                            duplicate = dup[0];
                            string msg = $"这张人脸与底库已有人员【{duplicate.Name}】相似度 {duplicate.Score:0.000}，可能是同一人。";
                            throw new ApiException(409, "need_confirm", msg, new
                            {
                                ok = false,
                                code = "need_confirm",
                                needConfirm = true,
                                error = msg,
                                message = msg,
                                duplicate = new { personId = duplicate.PersonId, name = duplicate.Name, score = R3(duplicate.Score) },
                                liveness = liveScore.HasValue ? (double?)R3(liveScore.Value) : null,
                                livenessThreshold = liveThreshold,
                            });
                        }
                        using (var thumb = engine.AlignFace(bmp, face))
                            person = gallery.Add(name, emb, "Web上传", thumb);
                        action = "added";
                        message = $"已注册【{person.Name}】（编号 {person.Id}），底库现有 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征。";
                    }
                }

                totalSw.Stop();
                return new
                {
                    ok = true,
                    action,
                    message,
                    person = new { id = person.Id, name = person.Name, sampleCount = person.SampleCount },
                    faceIndex = idx,
                    faceCount = det.Faces.Count,
                    liveness = liveScore.HasValue ? (double?)R3(liveScore.Value) : null,
                    livenessThreshold = liveThreshold,
                    timings = new
                    {
                        detectMs = R1(det.ElapsedMs),
                        livenessMs = R1(liveMs),
                        extractMs = R1(extractMs),
                        totalMs = R1(totalSw.Elapsed.TotalMilliseconds),
                    },
                    gallery = GalleryInfo(includeFolder: false),
                };
            }
        }

        public object GetGallery()
        {
            lock (gallerySync)
            {
                var persons = gallery.People.Select(p => new
                {
                    id = p.Id,
                    name = p.Name,
                    type = p.Type ?? "",
                    sampleCount = p.SampleCount,
                    createdLocal = p.CreatedLocal.ToString("yyyy-MM-dd HH:mm:ss"),
                    source = p.Source,
                    thumb = "/api/thumb/" + p.Id,
                }).ToList();
                return new
                {
                    ok = true,
                    gallery = GalleryInfo(includeFolder: true),
                    persons,
                };
            }
        }

        public object RemovePerson(int id)
        {
            lock (gallerySync)
            {
                if (!gallery.Remove(id))
                    throw new ApiException(404, "not_found", $"底库中没有编号 {id} 的人员");
                return new
                {
                    ok = true,
                    message = $"已删除编号 {id} 的人员。",
                    gallery = GalleryInfo(includeFolder: false),
                };
            }
        }

        /// <summary>读取某人的对齐缩略图 JPEG（无则返回 null）。</summary>
        public byte[] GetThumbJpeg(int id)
        {
            lock (gallerySync)
            {
                var p = gallery.FindById(id);
                if (p == null) return null;
                using (var bmp = gallery.LoadThumbBitmap(p))
                {
                    if (bmp == null) return null;
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Jpeg);
                        return ms.ToArray();
                    }
                }
            }
        }
        #endregion

        #region 内部辅助
        private sealed class FaceOutcome
        {
            public int Index;
            public FaceBox Face;
            public double LivenessMs;
            public double? Liveness;
            public bool LivenessPassed;
            public bool Blocked;
            public float[] Embedding;
            public double ExtractMs;
            public double SearchMs;
            public List<FaceMatch> Matches = new List<FaceMatch>();
            public bool Recognized;
        }

        private object GalleryInfo(bool includeFolder)
        {
            lock (gallerySync)
            {
                if (includeFolder)
                    return new { persons = gallery.PersonCount, embeddings = gallery.TotalEmbeddings, folder = gallery.Folder };
                return new { persons = gallery.PersonCount, embeddings = gallery.TotalEmbeddings };
            }
        }

        private static Bitmap Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new ApiException(400, "no_image", "没有收到图片数据（表单字段名应为 file 或 image）。");
            Bitmap bmp;
            try
            {
                bmp = FaceImage.LoadBitmap(bytes);
            }
            catch (Exception ex)
            {
                throw new ApiException(400, "bad_image", "图片无法解码（仅支持 jpg / png / bmp）：" + ex.Message);
            }
            if (bmp.Width < 1 || bmp.Height < 1 || (long)bmp.Width * bmp.Height > 40_000_000L)
            {
                int w = bmp.Width, h = bmp.Height;
                bmp.Dispose();
                throw new ApiException(400, "image_too_large", $"图片尺寸过大（{w}×{h}），请缩小后再上传。");
            }
            return bmp;
        }

        private static int LargestIndex(List<FaceBox> faces)
        {
            if (faces == null || faces.Count == 0) return -1;
            int best = 0;
            for (int i = 1; i < faces.Count; i++)
                if (faces[i].Area > faces[best].Area) best = i;
            return best;
        }

        private static string BuildSummary(FaceOutcome p, int faceCount, bool liveActive, float liveThreshold, float threshold)
        {
            string idxInfo = faceCount > 1 ? $"（当前人脸 {p.Index + 1}/{faceCount}，取面积最大的人脸）" : "";
            if (p.Blocked)
            {
                return $"识别被拒绝{idxInfo}：活体检测未通过（活体分 {p.Liveness.GetValueOrDefault():0.00} < 阈值 {liveThreshold:0.00}）\n" +
                       "照片 / 屏幕翻拍不能通过，请使用真实人脸。";
            }
            string text;
            if (p.Recognized)
            {
                var m = p.Matches[0];
                text = $"识别结果{idxInfo}：是【{m.Name}】（编号 {m.PersonId}）\n相似度 {m.Score:0.000} ≥ 阈值 {threshold:0.00}";
            }
            else if (p.Matches.Count == 0)
            {
                text = $"识别结果{idxInfo}：底库为空，请先注册人员。";
            }
            else
            {
                var m = p.Matches[0];
                text = $"识别结果{idxInfo}：未匹配到已注册人员\n最高候选【{m.Name}】{m.Score:0.000} < 阈值 {threshold:0.00}";
            }
            if (liveActive && p.Liveness.HasValue)
                text += $"\n活体检测：{(p.LivenessPassed ? "通过" : "未通过")}（{p.Liveness.Value:0.00} {(p.LivenessPassed ? "≥" : "<")} 阈值 {liveThreshold:0.00}）";
            return text;
        }

        /// <summary>识别成功时写入服务端日志（界面日志列表 + 日志文件）；同一人员 30 秒内去重。</summary>
        private void LogRecognized(FaceOutcome primary, bool liveActive)
        {
            if (primary == null || !primary.Recognized || primary.Matches.Count == 0) return;
            var m = primary.Matches[0];
            long now = Environment.TickCount64;
            lock (recognizeLogSync)
            {
                if (lastRecognizeLog.TryGetValue(m.PersonId, out long last) && now - last < RecognizeLogIntervalMs) return;
                lastRecognizeLog[m.PersonId] = now;
            }
            string type = string.IsNullOrWhiteSpace(m.Type) ? "" : "[" + m.Type + "] ";
            string live = liveActive && primary.Liveness.HasValue ? $"；活体 {primary.Liveness.Value:0.00}" : "";
            try
            {
                log(HostLogLevel.Info, $"识别记录：{type}{m.Name}（编号 {m.PersonId}，相似度 {m.Score:0.000}{live}）");
            }
            catch { }
        }

        private static double R1(double v) => Math.Round(v, 1);
        private static double R2(double v) => Math.Round(v, 2);
        private static double R3(double v) => Math.Round(v, 3);
        #endregion

        public void Dispose()
        {
            engine?.Dispose();
        }
    }
}
