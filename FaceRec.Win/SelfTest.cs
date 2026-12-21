using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

using FaceRec.Core;

namespace FaceRec.Win
{
    /// <summary>
    /// 命令行自测：FaceRec.Win.exe --selftest [图片目录] [camera]
    /// <para>用已知人脸照片验证：检测数量、同人/异人余弦、注册→1:N 识别（含底库落盘重载）、1 万人检索耗时；
    /// 带 camera 时再测一次摄像头抓帧。结果写到控制台和 selftest_result.txt，返回码 0 = 全部通过。</para>
    /// </summary>
    public static class SelfTest
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);
        [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE state, uint size);

        /// <summary>
        /// 自测进程没有前台窗口，Windows 11 会把它当成后台任务做 EcoQoS 降频（实测慢 10 倍以上）；
        /// 这里关掉本进程的电源节流并提到「高于正常」优先级，让命令行测出来的耗时接近界面实际表现。
        /// </summary>
        internal static void DisableBackgroundThrottling()
        {
            try
            {
                SetPriorityClass(GetCurrentProcess(), 0x00000080 /* HIGH_PRIORITY_CLASS */);
                var state = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = 0x1 /* PROCESS_POWER_THROTTLING_EXECUTION_SPEED */,
                    StateMask = 0,
                };
                SetProcessInformation(GetCurrentProcess(), 4 /* ProcessPowerThrottling */, ref state, (uint)Marshal.SizeOf(typeof(PROCESS_POWER_THROTTLING_STATE)));
            }
            catch { }
        }

        /// <summary>
        /// 诊断用：FaceRec.Win.exe --liveprobe [目录] [gpu]
        /// 对目录下所有图片跑检测 + 活体，打印每张脸的三类概率（排查阈值 / 翻拍样张时用）。
        /// </summary>
        private static int LiveProbe(string dir, bool gpu)
        {
            var sb = new StringBuilder();
            try
            {
                using var engine = new FaceEngine(ModelPaths.ResolveModelsDir(), gpu);
                sb.AppendLine($"设备 {engine.DeviceText}，活体 {(engine.Liveness != null ? "已加载" : "未加载：" + engine.LivenessError)}");
                var files = Directory.GetFiles(dir)
                    .Where(f => ".jpg.jpeg.png.bmp.tif.tiff".Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach (var file in files)
                {
                    using var bmp = FaceImage.LoadBitmap(file);
                    var det = engine.Detect(bmp);
                    sb.AppendLine($"[{Path.GetFileName(file)}] {bmp.Width}x{bmp.Height} 检出 {det.Faces.Count} 张脸，检测 {det.ElapsedMs:F1} ms");
                    foreach (var f in det.Faces)
                    {
                        string live = "";
                        if (engine.Liveness != null)
                        {
                            var lr = engine.EvaluateLiveness(bmp, f, out double ms);
                            live = $" 活体 {lr.LiveScore:F3}（伪 {lr.SpoofScore:F3}，概率 {lr.Probs[0]:F3}/{lr.Probs[1]:F3}/{lr.Probs[2]:F3}，{ms:F1} ms）";
                        }
                        sb.AppendLine($"  人脸({f.X1:F0},{f.Y1:F0})-({f.X2:F0},{f.Y2:F0}) 得分 {f.Score:F3}{live}");
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("ERROR " + ex.Message);
                Console.WriteLine(sb.ToString());
                return 1;
            }
            Console.WriteLine(sb.ToString());
            return 0;
        }

        public static int Run(string[] args)
        {
            DisableBackgroundThrottling();
            if (args.Any(a => string.Equals(a, "--liveprobe", StringComparison.OrdinalIgnoreCase)))
            {
                string probeDir = args.FirstOrDefault(a => !a.StartsWith("--")) ?? ".";
                return LiveProbe(probeDir, args.Any(a => string.Equals(a, "gpu", StringComparison.OrdinalIgnoreCase)));
            }
            var log = new StringBuilder();
            bool pass = true;
            void Line(string s) => log.AppendLine(s);
            void Check(string name, bool ok, string detail)
            {
                if (!ok) pass = false;
                Line($"[{(ok ? "PASS" : "FAIL")}] {name} {detail}");
            }

            string dir = args.FirstOrDefault(a => !a.StartsWith("--")
                                                 && !string.Equals(a, "camera", StringComparison.OrdinalIgnoreCase)
                                                 && !string.Equals(a, "gpu", StringComparison.OrdinalIgnoreCase))
                         ?? @"D:\paddle_work\face_test";
            bool testCamera = args.Any(a => string.Equals(a, "camera", StringComparison.OrdinalIgnoreCase));
            bool useGpuArg = args.Any(a => string.Equals(a, "gpu", StringComparison.OrdinalIgnoreCase));
            string tmpDir = Path.Combine(Path.GetTempPath(), "FaceRecSelftest_" + Guid.NewGuid().ToString("N"));
            var bitmaps = new List<Bitmap>();
            string[] names = { "obama.jpg", "obama2.jpg", "biden.jpg", "two_people.jpg" };
            var faces = new Dictionary<string, List<FaceBox>>();
            var largestEmb = new Dictionary<string, float[]>();
            var liveResults = new Dictionary<string, List<LivenessResult>>();

            try
            {
                Line($"== FaceRec.Win 自测  {DateTime.Now:yyyy-MM-dd HH:mm:ss} ==");
                Line("图片目录: " + dir);
                string modelsDir = ModelPaths.ResolveModelsDir();
                Line("模型目录: " + modelsDir);

                var sw = Stopwatch.StartNew();
                using var engine = new FaceEngine(modelsDir, useGpuArg);
                Line($"引擎加载: {sw.ElapsedMilliseconds} ms，设备 {engine.DeviceText}" +
                     (string.IsNullOrEmpty(engine.GpuFallbackReason) ? "" : "（" + engine.GpuFallbackReason + "）") +
                     (engine.Liveness != null ? "，活体模型已加载" : "，活体模型未加载：" + engine.LivenessError));

                // ---- 1. 检测 + 特征 ----
                var images = new Dictionary<string, Bitmap>();
                foreach (var n in names)
                {
                    string p = Path.Combine(dir, n);
                    if (!File.Exists(p)) continue;
                    var bmp = FaceImage.LoadBitmap(p);
                    bitmaps.Add(bmp);
                    images[n] = bmp;
                    var det = engine.Detect(bmp);
                    faces[n] = det.Faces;
                    Line($"\n[{n}] {bmp.Width}x{bmp.Height} 检出 {det.Faces.Count} 张脸，检测 {det.ElapsedMs:F1} ms");
                    var liveOfImage = new List<LivenessResult>();
                    liveResults[n] = liveOfImage;
                    for (int i = 0; i < det.Faces.Count; i++)
                    {
                        var f = det.Faces[i];
                        double embMs;
                        var emb = engine.Extract(bmp, f, out embMs);
                        double norm = Math.Sqrt(emb.Sum(v => v * (double)v));
                        string liveText = "";
                        if (engine.Liveness != null)
                        {
                            var lr = engine.EvaluateLiveness(bmp, f, out double liveMs);
                            liveOfImage.Add(lr);
                            liveText = $" 活体 {lr.LiveScore:F3}（伪 {lr.SpoofScore:F3}，概率 {lr.Probs[0]:F3}/{lr.Probs[1]:F3}/{lr.Probs[2]:F3}，{liveMs:F1} ms）";
                        }
                        Line($"  人脸{i + 1}: 得分 {f.Score:F3} 框({f.X1:F0},{f.Y1:F0})-({f.X2:F0},{f.Y2:F0}) " +
                             $"鼻({f.Landmarks[2].X:F0},{f.Landmarks[2].Y:F0}) 特征 {embMs:F1} ms 范数 {norm:F4} 前3维 {emb[0]:F3},{emb[1]:F3},{emb[2]:F3}{liveText}");
                        if (i == 0) largestEmb[n] = emb;
                    }
                }

                if (images.ContainsKey("obama.jpg") && faces["obama.jpg"].Count > 0)
                {
                    var labels = faces["obama.jpg"].Select((f, i) => new FaceLabel { Text = $"{i + 1} 测试人脸 {f.Score:0.00}", Color = FaceDraw.MatchColor }).ToList();
                    using var composed = FaceDraw.Compose(images["obama.jpg"], faces["obama.jpg"], labels, 0);
                    string compPath = Path.Combine(dir, "selftest_compose.jpg");
                    composed.Save(compPath, System.Drawing.Imaging.ImageFormat.Jpeg);
                    Check("叠加绘制 Compose", File.Exists(compPath) && new FileInfo(compPath).Length > 10000, compPath);
                }

                if (images.Count == 0)
                {
                    Check("测试图片", false, "目录里没有测试图片: " + dir);
                }
                else
                {
                    foreach (var kv in new[] { ("obama.jpg", 1), ("obama2.jpg", 1), ("biden.jpg", 1), ("two_people.jpg", 2) })
                    {
                        if (!faces.ContainsKey(kv.Item1)) continue;
                        Check($"检测数量 {kv.Item1}", faces[kv.Item1].Count == kv.Item2, $"期望 {kv.Item2} 实际 {faces[kv.Item1].Count}");
                    }

                    if (largestEmb.ContainsKey("obama.jpg") && largestEmb.ContainsKey("obama2.jpg") && largestEmb.ContainsKey("biden.jpg"))
                    {
                        float same = FlatIndex.Dot(largestEmb["obama.jpg"], largestEmb["obama2.jpg"], 0, 512);
                        float diff = FlatIndex.Dot(largestEmb["obama.jpg"], largestEmb["biden.jpg"], 0, 512);
                        Check("同人余弦 obama vs obama2", same > 0.45f, same.ToString("F4"));
                        Check("异人余弦 obama vs biden", diff < 0.35f, diff.ToString("F4"));
                        Check("同人/异人分离度", same - diff > 0.15f, (same - diff).ToString("F4"));

                        // ---- 2. 注册 + 1:N 识别 + 落盘重载 ----
                        var gallery = new FaceGallery(tmpDir);
                        gallery.Load();
                        var regSw = Stopwatch.StartNew();
                        using (var thumb = engine.AlignFace(images["obama.jpg"], faces["obama.jpg"][0]))
                            gallery.Add("Obama", largestEmb["obama.jpg"], "obama.jpg", thumb);
                        using (var thumb = engine.AlignFace(images["biden.jpg"], faces["biden.jpg"][0]))
                            gallery.Add("Biden", largestEmb["biden.jpg"], "biden.jpg", thumb);
                        Line($"\n注册 2 人耗时 {regSw.ElapsedMilliseconds} ms，底库特征 {gallery.TotalEmbeddings} 条，文件 {new FileInfo(gallery.GalleryFile).Length} 字节");

                        var qSw = Stopwatch.StartNew();
                        var matches = gallery.Search(largestEmb["obama2.jpg"], 5, 0f);
                        double searchMs = qSw.Elapsed.TotalMilliseconds;
                        Line("obama2.jpg 检索: " + string.Join(" | ", matches.Select(m => $"{m.Name} {m.Score:F4}")) + $"  {searchMs:F2} ms");
                        Check("1:N obama2 → Obama", matches.Count > 0 && matches[0].Name == "Obama" && matches[0].Score >= 0.45f,
                            matches.Count > 0 ? $"{matches[0].Name} {matches[0].Score:F4}" : "无结果");

                        // 重新加载校验落盘
                        var reloaded = new FaceGallery(tmpDir);
                        reloaded.Load();
                        var rMatches = reloaded.Search(largestEmb["obama2.jpg"], 5, 0f);
                        bool reloadOk = reloaded.PersonCount == 2 && reloaded.TotalEmbeddings == 2 && rMatches.Count > 0 && rMatches[0].Name == "Obama"
                                        && (rMatches[0].Score - (matches.Count > 0 ? matches[0].Score : 0f)) < 1e-4f;
                        Check("底库落盘重载", reloadOk, $"人数 {reloaded.PersonCount} 特征 {reloaded.TotalEmbeddings} 首名 {(rMatches.Count > 0 ? rMatches[0].Name : "-")}");

                        // 多人图：每个人脸各搜一次
                        if (faces.ContainsKey("two_people.jpg"))
                        {
                            var two = new List<string>();
                            var hits = new HashSet<string>();
                            foreach (var f in faces["two_people.jpg"])
                            {
                                double ms;
                                var e = engine.Extract(images["two_people.jpg"], f, out ms);
                                var m = reloaded.Search(e, 1, 0f);
                                if (m.Count > 0)
                                {
                                    two.Add($"{m[0].Name} {m[0].Score:F4}");
                                    if (m[0].Score >= 0.45f) hits.Add(m[0].Name);
                                }
                            }
                            Line("two_people.jpg 各脸识别: " + string.Join(" | ", two));
                            Check("多人图 two_people 识别", hits.Contains("Obama") && hits.Contains("Biden"), string.Join(",", hits));
                        }

                        // ---- 3. 万人规模 1:N 纯检索压测（随机归一化向量） ----
                        const int n = 10000;
                        const int dim = 512;
                        var rnd = new Random(20261219);
                        var vectors = new List<float[]>(n);
                        for (int i = 0; i < n; i++)
                        {
                            var v = new float[dim];
                            for (int k = 0; k < dim; k++) v[k] = (float)(rnd.NextDouble() * 2 - 1);
                            vectors.Add(FlatIndex.NormalizeCopy(v));
                        }
                        var flat = new FlatIndex(dim);
                        var bSw = Stopwatch.StartNew();
                        flat.Build(vectors);
                        double buildMs = bSw.Elapsed.TotalMilliseconds;
                        var queries = new List<float[]>(100);
                        for (int i = 0; i < 100; i++)
                        {
                            var v = new float[dim];
                            for (int k = 0; k < dim; k++) v[k] = (float)(rnd.NextDouble() * 2 - 1);
                            queries.Add(FlatIndex.NormalizeCopy(v));
                        }
                        var times = new List<double>(queries.Count);
                        foreach (var q in queries)
                        {
                            var tSw = Stopwatch.StartNew();
                            var top = flat.Search(q, 5);
                            times.Add(tSw.Elapsed.TotalMilliseconds);
                            if (top.Length != 5) throw new Exception("Top-K 结果数量不对");
                        }
                        double avg = times.Average(), min = times.Min(), max = times.Max();
                        Line($"\n{n} 人 × {dim} 维特征库（约 {n * dim * 4 / 1048576.0:F1} MB）建索引 {buildMs:F1} ms；100 次 Top5 检索 平均 {avg:F3} ms / 最小 {min:F3} / 最大 {max:F3}");
                        Check("万人 1:N 检索耗时", avg < 20.0 && max < 100.0, $"平均 {avg:F3} ms，最大 {max:F3} ms");
                    }
                }

                // ---- 3b. 扩展用例：每个用例独立 try/catch，互不影响 ----
                Line("\n---- 扩展用例 ----");
                void Case(string name, Func<string> body)
                {
                    try { Check(name, true, body()); }
                    catch (Exception ex) { Check(name, false, ex.GetType().Name + ": " + ex.Message); }
                }

                Case("空白图不误检", () =>
                {
                    using var blank = new Bitmap(320, 240, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(blank)) g.Clear(Color.FromArgb(128, 128, 128));
                    var det = engine.Detect(blank);
                    if (det.Faces.Count != 0) throw new Exception($"误检 {det.Faces.Count} 张");
                    return $"0 张，检测 {det.ElapsedMs:F1} ms";
                });

                Case("静默活体（真实照片放行）", () =>
                {
                    if (engine.Liveness == null) throw new Exception("活体模型未加载：" + engine.LivenessError);
                    var all = liveResults.Values.SelectMany(l => l).ToList();
                    if (all.Count == 0) throw new Exception("没有可评估的人脸");
                    float min = all.Min(r => r.LiveScore), max = all.Max(r => r.LiveScore);
                    double avgMs = all.Average(r => r.ElapsedMs);
                    float th = FaceContext.DefaultLivenessThreshold;
                    int failed = all.Count(r => r.LiveScore < th);
                    if (failed > 0) throw new Exception($"{all.Count} 张真实人脸中有 {failed} 张低于阈值 {th:0.00}（最低 {min:F3}）");
                    // 正确类别应明显占优（不用碰巧 1/3）
                    float maxOther = all.Max(r => Math.Max(r.Probs[LivenessDetector.LiveClassIndex == 0 ? 1 : 0], r.Probs[2]));
                    return $"真实照 {all.Count} 张全部 ≥ {th:0.00}：活体分 {min:F3}~{max:F3}，最高伪类概率 {maxOther:F3}，平均 {avgMs:F1} ms/张";
                });

                Case("活体模型缺失提示", () =>
                {
                    string missing = Path.Combine(tmpDir, "no_such_model.onnx");
                    string msg = null;
                    using (var so = new Microsoft.ML.OnnxRuntime.SessionOptions())
                    {
                        try { new LivenessDetector(missing, so); }
                        catch (FileNotFoundException ex) { msg = ex.Message; }
                    }
                    if (msg == null || !msg.Contains("minifasnet_v2.onnx")) throw new Exception("缺活体模型未给出明确提示");
                    return "缺 minifasnet_v2.onnx 时抛 FileNotFoundException 并带文件名";
                });

                Case("模型文件校验（缺失/残缺提示）", () =>
                {
                    string emptyDir = Path.Combine(tmpDir, "models_bad");
                    Directory.CreateDirectory(emptyDir);
                    string missing = null, broken = null;
                    try { ModelPaths.ValidateModels(emptyDir); } catch (FileNotFoundException ex) { missing = ex.Message; }
                    if (missing == null || !missing.Contains("det_10g.onnx")) throw new Exception("缺模型时提示不明确");
                    File.WriteAllBytes(Path.Combine(emptyDir, "det_10g.onnx"), new byte[1024]);
                    File.WriteAllBytes(Path.Combine(emptyDir, "w600k_r50.onnx"), new byte[1024]);
                    try { ModelPaths.ValidateModels(emptyDir); } catch (InvalidDataException ex) { broken = ex.Message; }
                    if (broken == null || !broken.Contains("不完整")) throw new Exception("残缺模型未识别");
                    return "缺失报中文文件名、残缺报大小不足";
                });

                if (largestEmb.ContainsKey("obama.jpg") && largestEmb.ContainsKey("obama2.jpg") && largestEmb.ContainsKey("biden.jpg"))
                {
                    Case("底库同名追加样脸 / 同人去重 / 阈值筛选", () =>
                    {
                        string gdir = Path.Combine(tmpDir, "gal_append");
                        var g2 = new FaceGallery(gdir);
                        g2.Load();
                        using (var thumb = engine.AlignFace(images["obama.jpg"], faces["obama.jpg"][0]))
                        {
                            var p = g2.Add("张三", largestEmb["obama.jpg"], "obama.jpg", thumb);
                            if (p.SampleCount != 1) throw new Exception("新注册样脸数不是 1");
                            string thumbPath = g2.ThumbPath(p);
                            if (!File.Exists(thumbPath) || new FileInfo(thumbPath).Length < 500) throw new Exception("缩略图未落盘");
                            g2.AddEmbedding(p, largestEmb["obama2.jpg"], null);
                            if (p.SampleCount != 2 || g2.TotalEmbeddings != 2 || g2.PersonCount != 1)
                                throw new Exception($"追加后计数异常 {p.SampleCount}/{g2.TotalEmbeddings}/{g2.PersonCount}");
                        }
                        var m = g2.Search(largestEmb["obama2.jpg"], 5, 0f);
                        if (m.Count != 1) throw new Exception($"同一人多条特征未去重，返回 {m.Count} 条");
                        if (m[0].Name != "张三" || m[0].Score < 0.999f) throw new Exception($"命中异常 {m[0].Name} {m[0].Score:F4}");
                        var none = g2.Search(largestEmb["biden.jpg"], 5, 0.5f);
                        if (none.Count != 0) throw new Exception("异人在 0.5 阈值下仍命中");
                        var low = g2.Search(largestEmb["biden.jpg"], 5, -1f);
                        if (low.Count != 1 || low[0].Score > 0.35f) throw new Exception($"异人最高分异常 {(low.Count > 0 ? low[0].Score : -1):F4}");
                        return $"2 条样脸去重为 1 人，同人 {m[0].Score:F4}，异人 {low[0].Score:F4}（阈值 0.5 不命中）";
                    });

                    Case("底库落盘重载 / 损坏文件检测", () =>
                    {
                        string gdir = Path.Combine(tmpDir, "gal_persist");
                        var g2 = new FaceGallery(gdir);
                        g2.Load();
                        using (var thumb = engine.AlignFace(images["obama.jpg"], faces["obama.jpg"][0]))
                            g2.Add("张三", largestEmb["obama.jpg"], "obama.jpg", thumb);
                        var g3 = new FaceGallery(gdir);
                        g3.Load();
                        if (g3.PersonCount != 1 || g3.TotalEmbeddings != 1) throw new Exception("重载后数量不一致");
                        var e = g3.People[0].Embeddings[0];
                        double maxDiff = 0;
                        for (int i = 0; i < e.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(e[i] - largestEmb["obama.jpg"][i]));
                        if (maxDiff > 1e-5) throw new Exception($"特征重载误差过大 {maxDiff:E2}");
                        long size = new FileInfo(g3.GalleryFile).Length;
                        string badDir = Path.Combine(tmpDir, "gal_bad");
                        Directory.CreateDirectory(badDir);
                        File.WriteAllText(Path.Combine(badDir, "gallery.bin"), "NOT_A_GALLERY");
                        bool caught = false;
                        try { new FaceGallery(badDir).Load(); } catch (InvalidDataException) { caught = true; }
                        if (!caught) throw new Exception("损坏文件未报 InvalidDataException");
                        return $"重载一致（特征误差 {maxDiff:E1}），文件 {size} 字节，坏文件报错正常";
                    });

                    Case("底库切换目录 / 删除 / 清空", () =>
                    {
                        string dirA = Path.Combine(tmpDir, "galA");
                        string dirB = Path.Combine(tmpDir, "galB");
                        var g2 = new FaceGallery(dirA);
                        g2.Load();
                        var pa = g2.Add("甲", largestEmb["obama.jpg"], "obama.jpg", engine.AlignFace(images["obama.jpg"], faces["obama.jpg"][0]));
                        string thumbA = g2.ThumbPath(pa);
                        g2.SwitchFolder(dirB);
                        if (g2.PersonCount != 0) throw new Exception("切换目录后仍带旧数据");
                        var pb = g2.Add("乙", largestEmb["biden.jpg"], "biden.jpg", engine.AlignFace(images["biden.jpg"], faces["biden.jpg"][0]));
                        if (g2.PersonCount != 1 || g2.People[0].Name != "乙") throw new Exception("新目录注册失败");
                        g2.SwitchFolder(dirA);
                        if (g2.PersonCount != 1 || g2.People[0].Name != "甲") throw new Exception("切回原目录数据丢失");
                        if (!g2.Remove(pa.Id)) throw new Exception("删除返回失败");
                        if (g2.PersonCount != 0 || File.Exists(thumbA)) throw new Exception("删除后记录/缩略图残留");
                        g2.Add("丙", largestEmb["biden.jpg"], "biden.jpg", null);
                        g2.Add("丁", largestEmb["obama.jpg"], "obama.jpg", null);
                        g2.Clear();
                        var gCheck = new FaceGallery(dirA);
                        gCheck.Load();
                        if (gCheck.PersonCount != 0 || gCheck.TotalEmbeddings != 0) throw new Exception("清空后仍有残留");
                        return "切换/删除（含缩略图）/清空并重载校验通过";
                    });

                    Case("5 万人 1:N 检索压测", () =>
                    {
                        const int n2 = 50000, dim = 512;
                        var rnd2 = new Random(7);
                        var vecs = new List<float[]>(n2);
                        for (int i = 0; i < n2; i++)
                        {
                            var v = new float[dim];
                            for (int k = 0; k < dim; k++) v[k] = (float)(rnd2.NextDouble() * 2 - 1);
                            vecs.Add(FlatIndex.NormalizeCopy(v));
                        }
                        var idx2 = new FlatIndex(dim);
                        var bSw = Stopwatch.StartNew();
                        idx2.Build(vecs);
                        double buildMs = bSw.Elapsed.TotalMilliseconds;
                        var times2 = new List<double>(20);
                        for (int i = 0; i < 20; i++)
                        {
                            var q = new float[dim];
                            for (int k = 0; k < dim; k++) q[k] = (float)(rnd2.NextDouble() * 2 - 1);
                            q = FlatIndex.NormalizeCopy(q);
                            var tSw = Stopwatch.StartNew();
                            var top = idx2.Search(q, 5);
                            times2.Add(tSw.Elapsed.TotalMilliseconds);
                            if (top.Length != 5) throw new Exception("Top5 数量异常");
                        }
                        double avg2 = times2.Average(), max2 = times2.Max();
                        if (avg2 > 50) throw new Exception($"平均检索过慢 {avg2:F1} ms");
                        return $"{n2} 人（约 {n2 * (double)dim * 4 / 1048576.0:F1} MB）建索引 {buildMs:F1} ms，20 次 Top5 平均 {avg2:F2} ms / 最大 {max2:F2} ms";
                    });
                }

                // ---- 4. 摄像头（可选） ----
                if (testCamera)
                {
                    using var cam = new CameraSession();
                    bool opened = cam.Open(0, out string err);
                    Line($"\n摄像头: {(opened ? $"已打开 {cam.FrameWidth}x{cam.FrameHeight}" : "打开失败 " + err)}");
                    if (opened)
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            using var frame = cam.Grab();
                            Line($"  抓帧{i + 1}: {(frame == null ? "null" : frame.Width + "x" + frame.Height)}");
                            if (i == 0 && frame != null)
                            {
                                string snap = Path.Combine(dir, "camera_snapshot.jpg");
                                frame.Save(snap, System.Drawing.Imaging.ImageFormat.Jpeg);
                                if (images.Count > 0)
                                {
                                    var det = engine.Detect(frame);
                                    Line($"  抓帧检测: {det.Faces.Count} 张脸，{det.ElapsedMs:F1} ms（快照已存 {snap}）");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                pass = false;
                Line("[EXCEPTION] " + ex);
            }
            finally
            {
                foreach (var b in bitmaps) { try { b.Dispose(); } catch { } }
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }

            log.AppendLine(pass ? "\n== 自测通过 ==" : "\n== 自测失败 ==");
            string text = log.ToString();
            try { Console.WriteLine(text); } catch { }
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selftest_result.txt"), text); } catch { }
            return pass ? 0 : 1;
        }
    }
}
